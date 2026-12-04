// Copyright (c) 2026 LeXtudio Inc.
// SPDX-License-Identifier: MIT

using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Media;

using ICSharpCode.AvalonEdit.Document;
using ICSharpCode.AvalonEdit.Rendering;
using TextMateSharp.Grammars;
using TextMateSharp.Themes;
using TextMateFontStyle = TextMateSharp.Themes.FontStyle;

namespace ICSharpCode.AvalonEdit.TextMate
{
	/// <summary>Describes why a <see cref="TextMateHighlightingColorizer"/> disabled itself.</summary>
	public sealed class TextMateFailedEventArgs : EventArgs
	{
		public TextMateFailedEventArgs(Exception exception) { Exception = exception; }
		public Exception Exception { get; }
	}

	/// <summary>
	/// Applies TextMate grammar tokens to AvalonEdit visual lines.  The TextMate rule stack is
	/// retained per document line, so multi-line comments and strings are colored correctly even
	/// when AvalonEdit asks to render a later, virtualized line first.
	/// </summary>
	public sealed class TextMateHighlightingColorizer : DocumentColorizingTransformer, IDisposable, IMinimapColorizer
	{
		readonly TextDocument document;
		readonly TextView textView;
		readonly IGrammar grammar;
		readonly Theme theme;
		readonly SortedDictionary<int, LineTokens> lines = new SortedDictionary<int, LineTokens>();
		const int MaximumCachedLines = 2000;
		const int MaximumLinesTokenizedPerRender = 512;
		static readonly TimeSpan MaximumTokenizeTimePerRender = TimeSpan.FromMilliseconds(100);
		bool failed;
		// One tokenization budget per render pass. A pass is the run of ColorizeLine calls with
		// no more than PassGap between them; every line of the pass shares the same budget.
		static readonly TimeSpan PassGap = TimeSpan.FromMilliseconds(50);
		readonly System.Diagnostics.Stopwatch passBudget = new System.Diagnostics.Stopwatch();
		long lastActivityTicks;
		bool redrawScheduled;
		const int MaximumConsecutiveTimeouts = 5;
		int consecutiveTimeouts;

		/// <summary>
		/// Raised once, on the UI thread, after tokenization failed. The colorizer has then disabled
		/// itself and removed itself from <see cref="TextView.LineTransformers"/>, so a host can
		/// log the exception and install a fallback highlighter.
		/// </summary>
		public event EventHandler<TextMateFailedEventArgs> Failed;

		public TextMateHighlightingColorizer(TextDocument document, TextView textView, IGrammar grammar, Theme theme)
		{
			this.document = document;
			this.textView = textView;
			this.grammar = grammar;
			this.theme = theme;
			document.Changed += DocumentChanged;
		}

		void DocumentChanged(object sender, DocumentChangeEventArgs e)
		{
			int firstChangedLine = document.GetLineByOffset(Math.Min(e.Offset, document.TextLength)).LineNumber;
			foreach (int lineNumber in lines.Keys.Where(lineNumber => lineNumber >= firstChangedLine).ToArray())
				lines.Remove(lineNumber);
		}

		public void Dispose()
		{
			document.Changed -= DocumentChanged;
			lines.Clear();
		}

		protected override void ColorizeLine(DocumentLine line)
		{
			if (failed)
				return;
			try {
				var tokens = GetTokens(line.LineNumber);
				foreach (var token in tokens.Tokens) {
					var style = GetStyle(token.Scopes);
					var rule = style.Rule;
					if (rule == null || (rule.foreground == 0 && rule.fontStyle == TextMateFontStyle.NotSet))
						continue;

					int start = line.Offset + Math.Min(token.StartIndex, line.Length);
					int end = line.Offset + Math.Min(token.EndIndex, line.Length);
					if (end <= start)
						continue;

					var brush = style.Brush;
					ChangeLinePart(start, end, element => ApplyTheme(element, rule, brush));
				}
			} catch (Exception ex) {
				Fail(ex);
			}
		}

		// ITokenizeLineResult does not expose StoppedEarly; the public property sits on the
		// package's internal implementation, so read it reflectively (false when absent).
		static System.Reflection.PropertyInfo stoppedEarlyProperty;
		static bool StoppedEarly(ITokenizeLineResult result)
		{
			var property = stoppedEarlyProperty ?? (stoppedEarlyProperty = result.GetType().GetProperty("StoppedEarly"));
			return property != null && property.GetValue(result) is true;
		}

		void Fail(Exception ex)
		{
			if (failed)
				return;
			failed = true;
			System.Diagnostics.Trace.TraceWarning($"TextMate tokenization failed for '{document.FileName}': {ex}");
			document.Changed -= DocumentChanged;
			lines.Clear();
			// ColorizeLine runs inside rendering: change the transformer list afterwards.
			textView.Dispatcher.BeginInvoke(new Action(() => {
				textView.LineTransformers.Remove(this);
				Failed?.Invoke(this, new TextMateFailedEventArgs(ex));
			}));
		}

		/// <summary>Test hook: behaves as if tokenization had thrown.</summary>
		[System.ComponentModel.EditorBrowsable(System.ComponentModel.EditorBrowsableState.Never)]
		public void SimulateFailure() => Fail(new InvalidOperationException("Simulated TextMate failure."));

		LineTokens GetTokens(int lineNumber)
		{
			if (lines.TryGetValue(lineNumber, out var result))
				return result;

			IStateStack state = StateStack.NULL;
			int firstMissingLine = 1;
			foreach (var cachedLine in lines.Reverse()) {
				if (cachedLine.Key >= lineNumber)
					continue;
				state = cachedLine.Value.NextState;
				firstMissingLine = cachedLine.Key + 1;
				break;
			}

			// Rendering is on the UI thread. Do not synchronously walk an entire large file
			// merely because a virtualized line is first requested near its end.
			int lastLineToTokenize = Math.Min(lineNumber, firstMissingLine + MaximumLinesTokenizedPerRender - 1);
			long now = System.Diagnostics.Stopwatch.GetTimestamp();
			if (!passBudget.IsRunning || TimeSpan.FromSeconds((now - lastActivityTicks) / (double)System.Diagnostics.Stopwatch.Frequency) > PassGap)
				passBudget.Restart();
			for (int current = firstMissingLine; current <= lastLineToTokenize; current++) {
				if (passBudget.Elapsed > MaximumTokenizeTimePerRender) {
					lastActivityTicks = System.Diagnostics.Stopwatch.GetTimestamp();
					ScheduleRedraw();
					return LineTokens.Empty;
				}
				var line = document.GetLineByNumber(current);
				var resultForLine = grammar.TokenizeLine(document.GetText(line), state, TimeSpan.FromMilliseconds(50));
				// A line cut short by the timeout carries truncated tokens and a mid-line rule
				// stack; caching it would mis-color every later line. Treat it as a failure.
				if (StoppedEarly(resultForLine)) {
					// A cold grammar (regex compilation, JIT) can exceed the limit once; the
					// engine keeps what it compiled, so retry on a later pass and only give up
					// when the line keeps timing out.
					if (++consecutiveTimeouts >= MaximumConsecutiveTimeouts)
						throw new TimeoutException($"TextMate tokenization of line {current} repeatedly exceeded its time limit.");
					lastActivityTicks = System.Diagnostics.Stopwatch.GetTimestamp();
					ScheduleRedraw();
					return LineTokens.Empty;
				}
				consecutiveTimeouts = 0;
				state = resultForLine.RuleStack;
				lines[current] = new LineTokens(resultForLine.Tokens, state);
			}
			// Trim the entries farthest from the requested line, never the one just computed.
			while (lines.Count > MaximumCachedLines) {
				int first = lines.Keys.First(), last = lines.Keys.Last();
				lines.Remove(Math.Abs(lineNumber - first) >= Math.Abs(last - lineNumber) ? first : last);
			}
			lastActivityTicks = System.Diagnostics.Stopwatch.GetTimestamp();
			if (lastLineToTokenize != lineNumber) {
				ScheduleRedraw();
				return LineTokens.Empty;
			}
			return lines[lineNumber];
		}

		// Lines left untokenized by the budget are retried in a later pass.
		void ScheduleRedraw()
		{
			if (redrawScheduled || failed)
				return;
			redrawScheduled = true;
			textView.Dispatcher.BeginInvoke(new Action(() => {
				redrawScheduled = false;
				// The next pass must get a fresh budget even though it starts within PassGap
				// of the last activity; otherwise an exhausted budget would repost forever.
				passBudget.Reset();
				if (!failed)
					textView.Redraw();
			}), System.Windows.Threading.DispatcherPriority.Background);
		}

		/// <summary>Tokenizes a line and returns its tokens with their resolved theme foreground colours.</summary>
		public IEnumerable<TokenColor> GetTokenColors(int lineNumber)
		{
			var line = document.GetLineByNumber(lineNumber);
			return GetTokens(lineNumber).Tokens.Select(token => {
				var rule = GetThemeRule(token.Scopes);
				return new TokenColor(
					document.GetText(line.Offset + token.StartIndex, Math.Max(0, Math.Min(token.EndIndex, line.Length) - token.StartIndex)),
					rule == null || rule.foreground == 0 ? null : theme.GetColor(rule.foreground));
			});
		}

		/// <inheritdoc/>
		public IEnumerable<MinimapColorSpan> GetMinimapColors(int lineNumber)
		{
			if (failed) return Array.Empty<MinimapColorSpan>();
			try {
				return GetTokens(lineNumber).Tokens.Select(token => {
					var brush = GetStyle(token.Scopes).Brush;
					return new MinimapColorSpan(token.StartIndex, Math.Max(0, token.EndIndex - token.StartIndex), brush);
				}).ToArray();
			} catch (Exception ex) {
				Fail(ex);
				return Array.Empty<MinimapColorSpan>();
			}
		}

		sealed class TokenStyle
		{
			public TokenStyle(ThemeTrieElementRule rule, Brush brush) { Rule = rule; Brush = brush; }
			public ThemeTrieElementRule Rule { get; }
			public Brush Brush { get; }
		}

		// Theme matching and brush creation are per scope stack, not per token occurrence.
		readonly Dictionary<string, TokenStyle> styles = new Dictionary<string, TokenStyle>();

		// Resolves colours here, inside ColorizeLine's try, so an unparsable theme colour fails
		// (and disables the colorizer) rather than surfacing later in AvalonEdit's render pass.
		TokenStyle GetStyle(IList<string> scopes)
		{
			string key = string.Join(" ", scopes);
			if (!styles.TryGetValue(key, out var style)) {
				var rule = GetThemeRule(scopes);
				style = new TokenStyle(rule, rule == null ? null : CreateBrush(rule));
				styles[key] = style;
			}
			return style;
		}

		ThemeTrieElementRule GetThemeRule(IList<string> scopes)
		{
			var matches = theme.Match(scopes);
			// Theme.Match returns rules in descending specificity, beginning with the
			// innermost scope.  The first rule is therefore the VS Code/TextMate rule
			// which actually colors this token.
			return matches.Count == 0 ? null : matches[0];
		}

		Brush CreateBrush(ThemeTrieElementRule rule)
		{
			if (rule.foreground == 0)
				return null;
			string color = theme.GetColor(rule.foreground);
			if (string.IsNullOrEmpty(color))
				return null;
			var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(color));
			brush.Freeze();
			return brush;
		}

		static void ApplyTheme(VisualLineElement element, ThemeTrieElementRule rule, Brush brush)
		{
			var properties = element.TextRunProperties;
			if (brush != null)
				properties.SetForegroundBrush(brush);
			if ((rule.fontStyle & TextMateFontStyle.Italic) != 0)
				properties.SetTypeface(new Typeface(properties.Typeface.FontFamily, FontStyles.Italic, properties.Typeface.Weight, properties.Typeface.Stretch));
			if ((rule.fontStyle & TextMateFontStyle.Bold) != 0)
				properties.SetTypeface(new Typeface(properties.Typeface.FontFamily, properties.Typeface.Style, FontWeights.Bold, properties.Typeface.Stretch));
		}

		sealed class LineTokens
		{
			public static readonly LineTokens Empty = new LineTokens(Array.Empty<IToken>(), StateStack.NULL);
			public LineTokens(IToken[] tokens, IStateStack nextState)
			{
				Tokens = tokens;
				NextState = nextState;
			}

			public IToken[] Tokens { get; }
			public IStateStack NextState { get; }
		}

		public sealed class TokenColor
		{
			public TokenColor(string text, string foreground) { Text = text; Foreground = foreground; }
			public string Text { get; }
			public string Foreground { get; }
		}
	}
}
