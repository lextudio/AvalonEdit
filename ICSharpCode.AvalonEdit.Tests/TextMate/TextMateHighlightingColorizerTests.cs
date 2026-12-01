// Copyright (c) 2026 LeXtudio Inc.
// SPDX-License-Identifier: MIT

using System;
using System.Linq;
using System.Windows.Threading;
using ICSharpCode.AvalonEdit.Document;
using ICSharpCode.AvalonEdit.Rendering;
using NUnit.Framework;
using TextMateSharp.Grammars;
using TextMateSharp.Registry;

namespace ICSharpCode.AvalonEdit.TextMate
{
	[TestFixture]
	public class TextMateHighlightingColorizerTests
	{
		static TextMateHighlightingColorizer CreateCSharpColorizer(string text, out TextView textView)
		{
			var options = new RegistryOptions(ThemeName.DarkPlus);
			var registry = new Registry(options);
			var grammar = registry.LoadGrammar(options.GetScopeByExtension(".cs"));
			Assert.That(grammar, Is.Not.Null, "The bundled C# grammar must load.");
			textView = new TextView { Document = new TextDocument(text) };
			var colorizer = new TextMateHighlightingColorizer((TextDocument)textView.Document, textView, grammar, registry.GetTheme());
			textView.LineTransformers.Add(colorizer);
			return colorizer;
		}

		// A cold grammar may time out its first lines; the colorizer then answers with no tokens
		// and expects a later pass, so retry like a repeated render would.
		static string ColorOf(TextMateHighlightingColorizer colorizer, int line, string text)
		{
			for (int i = 0; i < 100; i++) {
				var token = colorizer.GetTokenColors(line).FirstOrDefault(t => t.Text == text);
				if (token != null)
					return token.Foreground;
				// Let the scheduled redraw run: it starts the next pass with a fresh budget.
				Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ContextIdle);
			}
			Assert.Fail($"No token '{text}' on line {line}.");
			return null;
		}

		[Test]
		public void TokenColors_ResolveThemeForegroundForKeywords()
		{
			var colorizer = CreateCSharpColorizer("class A { }", out _);
			Assert.That(ColorOf(colorizer, 1, "class"), Is.Not.Null.And.Not.Empty);
		}

		[Test]
		public void MultiLineComment_RetainsRuleStackOnLaterLines()
		{
			// Line 2 is inside the block comment, line 4 is a keyword again.
			var colorizer = CreateCSharpColorizer("/* a\nclass\n*/\nclass A { }", out _);
			string insideComment = ColorOf(colorizer, 2, "class");
			string keyword = ColorOf(colorizer, 4, "class");
			Assert.That(insideComment, Is.Not.EqualTo(keyword));
		}

		[Test]
		public void LateLine_IsReachedAfterEarlierLinesAreTokenized()
		{
			// Requesting a late line must still carry state from the lines before it, even when
			// the colorizer tokenizes in bounded chunks.
			var text = "/*" + string.Concat(Enumerable.Repeat("\nx", 1500)) + "\n*/\nclass A { }";
			var colorizer = CreateCSharpColorizer(text, out var textView);
			int lastLine = textView.Document.LineCount;
			string color = ColorOf(colorizer, lastLine, "class");
			Assert.That(color, Is.Not.Null.And.Not.Empty);
		}

		[Test]
		public void Failure_RaisesFailedAndRemovesTheColorizer()
		{
			var colorizer = CreateCSharpColorizer("class A { }", out var textView);
			Exception failure = null;
			colorizer.Failed += (_, e) => failure = e.Exception;

			colorizer.SimulateFailure();
			// The removal is posted to the dispatcher; flush it.
			Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ContextIdle);

			Assert.That(failure, Is.Not.Null);
			Assert.That(textView.LineTransformers, Does.Not.Contain(colorizer));
		}
	}
}
