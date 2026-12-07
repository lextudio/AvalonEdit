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
		// Cached lines by line number. Entries below the first dirty line are trusted; an entry at
		// or after it is unverified until tokenization reaches it with the same start state.
		SortedList<int, LineTokens> lines = new SortedList<int, LineTokens>();
		// Lines which must be tokenized again: the first line of each change, and any cached
		// line whose start state turned out to differ from the state now reaching it.
		SortedSet<int> dirtyLines = new SortedSet<int>();
		int lineCountBeforeChange;
		int tokenizedLineCount;
		const int MaximumCachedLines = 2000;
		/// <summary>
		/// Lines longer than this (in characters) are not tokenized: they get no colors and hand the
		/// rule stack on unchanged. A minified file's single huge line would otherwise exceed the
		/// tokenization time limit again and again and disable highlighting for the whole document.
		/// The value is VS Code's default <c>editor.maxTokenizationLineLength</c>.
		/// </summary>
		public const int MaximumTokenizedLineLength = 20000;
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
			document.Changing += DocumentChanging;
			document.Changed += DocumentChanged;
		}

		/// <summary>Test hook: the number of lines tokenized by the grammar so far.</summary>
		[System.ComponentModel.EditorBrowsable(System.ComponentModel.EditorBrowsableState.Never)]
		public int TokenizedLineCount => tokenizedLineCount;

		void DocumentChanging(object sender, DocumentChangeEventArgs e)
		{
			lineCountBeforeChange = document.LineCount;
		}

		// Only the changed lines lose their tokens. Later lines keep theirs (renumbered when the
		// line count changed) and are tokenized again only while the rule stack reaching them
		// differs from the one they were tokenized with.
		void DocumentChanged(object sender, DocumentChangeEventArgs e)
		{
			if (lines.Count == 0) {
				dirtyLines.Clear();
				return;
			}
			int firstChangedLine = document.GetLineByOffset(Math.Min(e.Offset, document.TextLength)).LineNumber;
			if (firstChangedLine > lines.Keys[lines.Count - 1])
				return;
			int lastChangedLine = document.GetLineByOffset(Math.Min(e.Offset + e.InsertionLength, document.TextLength)).LineNumber;
			int delta = document.LineCount - lineCountBeforeChange;
			int lastChangedLineBefore = lastChangedLine - delta;

			if (delta == 0 && firstChangedLine == lastChangedLineBefore) {
				lines.Remove(firstChangedLine);
			} else {
				var newLines = new SortedList<int, LineTokens>(lines.Count);
				for (int i = 0; i < lines.Count; i++) {
					int lineNumber = lines.Keys[i];
					if (lineNumber < firstChangedLine)
						newLines.Add(lineNumber, lines.Values[i]);
					else if (lineNumber > lastChangedLineBefore)
						newLines.Add(lineNumber + delta, lines.Values[i]);
				}
				lines = newLines;
				var newDirtyLines = new SortedSet<int>();
				foreach (int lineNumber in dirtyLines) {
					if (lineNumber < firstChangedLine)
						newDirtyLines.Add(lineNumber);
					else if (lineNumber > lastChangedLineBefore)
						newDirtyLines.Add(lineNumber + delta);
				}
				dirtyLines = newDirtyLines;
			}
			// With nothing cached after the change there is nothing left to verify.
			if (lines.Count > 0 && lines.Keys[lines.Count - 1] > firstChangedLine)
				dirtyLines.Add(firstChangedLine);
			else
				dirtyLines.Remove(firstChangedLine);
		}

		public void Dispose()
		{
			document.Changing -= DocumentChanging;
			document.Changed -= DocumentChanged;
			lines.Clear();
			dirtyLines.Clear();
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
			document.Changing -= DocumentChanging;
			document.Changed -= DocumentChanged;
			lines.Clear();
			dirtyLines.Clear();
			// ColorizeLine runs inside rendering: change the transformer list afterwards.
			textView.Dispatcher.BeginInvoke(new Action(() => {
				textView.LineTransformers.Remove(this);
				Failed?.Invoke(this, new TextMateFailedEventArgs(ex));
			}));
		}

		/// <summary>Test hook: behaves as if tokenization had thrown.</summary>
		[System.ComponentModel.EditorBrowsable(System.ComponentModel.EditorBrowsableState.Never)]
		public void SimulateFailure() => Fail(new InvalidOperationException("Simulated TextMate failure."));

		int FirstDirtyLine => dirtyLines.Count == 0 ? int.MaxValue : dirtyLines.Min;

		// The index of the last cached line before lineNumber, or -1.
		int IndexOfLastCachedLineBefore(int lineNumber)
		{
			var keys = lines.Keys;
			int low = 0, high = keys.Count - 1, found = -1;
			while (low <= high) {
				int middle = low + (high - low) / 2;
				if (keys[middle] < lineNumber) {
					found = middle;
					low = middle + 1;
				} else {
					high = middle - 1;
				}
			}
			return found;
		}

		// The answer while a line cannot be tokenized in this pass: its previous tokens when it
		// still has them (its text is unchanged, only its start state is unverified), so that an
		// edit far above does not blank the visible lines until tokenization catches up.
		LineTokens Unfinished(int lineNumber)
		{
			lastActivityTicks = System.Diagnostics.Stopwatch.GetTimestamp();
			ScheduleRedraw();
			return lines.TryGetValue(lineNumber, out var stale) ? stale : LineTokens.Empty;
		}

		LineTokens GetTokens(int lineNumber)
		{
			int firstDirtyLine = FirstDirtyLine;
			if (lineNumber < firstDirtyLine && lines.TryGetValue(lineNumber, out var result))
				return result;

			// Start after the nearest trusted line.
			IStateStack state = StateStack.NULL;
			int current = 1;
			int index = IndexOfLastCachedLineBefore(Math.Min(lineNumber, firstDirtyLine));
			if (index >= 0) {
				state = lines.Values[index].NextState;
				current = lines.Keys[index] + 1;
			}

			// Rendering is on the UI thread. Do not synchronously walk an entire large file
			// merely because a virtualized line is first requested near its end.
			int tokenized = 0;
			long now = System.Diagnostics.Stopwatch.GetTimestamp();
			if (!passBudget.IsRunning || TimeSpan.FromSeconds((now - lastActivityTicks) / (double)System.Diagnostics.Stopwatch.Frequency) > PassGap)
				passBudget.Restart();
			for (; current <= lineNumber; current++) {
				// A trusted line only hands on its state.
				if (current < FirstDirtyLine && lines.TryGetValue(current, out var known)) {
					state = known.NextState;
					continue;
				}
				var line = document.GetLineByNumber(current);
				if (line.Length > MaximumTokenizedLineLength) {
					// Costs nothing, so it does not count against the pass budget either.
					Store(current, new LineTokens(Array.Empty<IToken>(), state, state));
					continue;
				}
				if (tokenized >= MaximumLinesTokenizedPerRender || passBudget.Elapsed > MaximumTokenizeTimePerRender)
					return Unfinished(lineNumber);
				var resultForLine = grammar.TokenizeLine(document.GetText(line), state, TimeSpan.FromMilliseconds(50));
				// A line cut short by the timeout carries truncated tokens and a mid-line rule
				// stack; caching it would mis-color every later line. Treat it as a failure.
				if (StoppedEarly(resultForLine)) {
					// A cold grammar (regex compilation, JIT) can exceed the limit once; the
					// engine keeps what it compiled, so retry on a later pass and only give up
					// when the line keeps timing out.
					if (++consecutiveTimeouts >= MaximumConsecutiveTimeouts)
						throw new TimeoutException($"TextMate tokenization of line {current} repeatedly exceeded its time limit.");
					return Unfinished(lineNumber);
				}
				consecutiveTimeouts = 0;
				Store(current, new LineTokens(resultForLine.Tokens, state, resultForLine.RuleStack));
				state = resultForLine.RuleStack;
				tokenized++;
				tokenizedLineCount++;
			}
			// Trim the entries farthest from the requested line, never the one just computed.
			while (lines.Count > MaximumCachedLines) {
				int first = lines.Keys[0], last = lines.Keys[lines.Count - 1];
				lines.RemoveAt(Math.Abs(lineNumber - first) >= Math.Abs(last - lineNumber) ? 0 : lines.Count - 1);
			}
			lastActivityTicks = System.Diagnostics.Stopwatch.GetTimestamp();
			return lines[lineNumber];
		}

		void Store(int lineNumber, LineTokens tokens)
		{
			lines[lineNumber] = tokens;
			dirtyLines.Remove(lineNumber);
			// The next line stays valid when it was tokenized from this same state: that is where
			// re-tokenization after an edit stops. Otherwise it is stale, and it may be on screen
			// with its old colors (TextView redraws only the changed lines).
			if (lines.TryGetValue(lineNumber + 1, out var next) && !Equals(next.StartState, tokens.NextState)) {
				dirtyLines.Add(lineNumber + 1);
				ScheduleRedraw();
			}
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
			public static readonly LineTokens Empty = new LineTokens(Array.Empty<IToken>(), StateStack.NULL, StateStack.NULL);
			public LineTokens(IToken[] tokens, IStateStack startState, IStateStack nextState)
			{
				Tokens = tokens;
				StartState = startState;
				NextState = nextState;
			}

			public IToken[] Tokens { get; }
			/// <summary>The rule stack this line was tokenized with.</summary>
			public IStateStack StartState { get; }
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
