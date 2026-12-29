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

		static readonly TimeSpan Patience = TimeSpan.FromSeconds(30);

		// Lets a scheduled redraw and the batches of a background job run.
		static void Pump()
		{
			System.Threading.Thread.Sleep(2);
			Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ContextIdle);
		}

		// A line beyond the render budget is tokenized by a background job, and a cold grammar may
		// time out its first lines; the colorizer then answers with no tokens and expects a later
		// pass, so ask again like a repeated render would.
		static string ColorOf(TextMateHighlightingColorizer colorizer, int line, string text)
		{
			var watch = System.Diagnostics.Stopwatch.StartNew();
			while (watch.Elapsed < Patience) {
				var token = colorizer.GetTokenColors(line).FirstOrDefault(t => t.Text == text);
				if (token != null)
					return token.Foreground;
				Pump();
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
		public void Scopes_TellStringsAndCommentsFromCode()
		{
			var colorizer = CreateCSharpColorizer("var a = \"b\"; // c\nvar d = \"unclosed", out _);
			ColorOf(colorizer, 2, "var");
			string At(int line, int column) => string.Join(" ", colorizer.GetScopes(line, column));
			Assert.That(At(1, 0), Does.StartWith("source.cs").And.Not.Contains("string"));
			Assert.That(At(1, 9), Does.Contain("string.quoted.double"));
			Assert.That(At(1, 16), Does.Contain("comment.line"));
			Assert.That(At(2, 10), Does.Contain("string.quoted.double"));
			Assert.That(colorizer.GetScopes(1, 500), Is.Empty);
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

		const int EditedDocumentLines = 200;

		// Tokenizes every line of a document of identical one-line classes.
		static TextMateHighlightingColorizer CreateTokenizedDocument(out TextDocument document, out string keyword)
		{
			var text = string.Join("\n", Enumerable.Repeat("class A { }", EditedDocumentLines));
			var colorizer = CreateCSharpColorizer(text, out var textView);
			document = (TextDocument)textView.Document;
			keyword = ColorOf(colorizer, document.LineCount, "class");
			Assert.That(colorizer.TokenizedLineCount, Is.EqualTo(EditedDocumentLines));
			return colorizer;
		}

		// Renders until the last line's "class" is (or is no longer) a keyword token: a stale line
		// keeps its previous tokens until tokenization reaches it, and inside a comment the word
		// is not a token of its own.
		static void WaitForLastLine(TextMateHighlightingColorizer colorizer, TextDocument document, string keyword, bool isKeyword)
		{
			var watch = System.Diagnostics.Stopwatch.StartNew();
			while (watch.Elapsed < Patience) {
				// No tokens at all means "not tokenized yet", not "not a keyword".
				var tokens = colorizer.GetTokenColors(document.LineCount).ToArray();
				bool keywordNow = tokens.Any(t => t.Text == "class" && t.Foreground == keyword);
				if (tokens.Length > 0 && keywordNow == isKeyword)
					return;
				Pump();
			}
			Assert.Fail("The last line never reached the expected colour.");
		}

		[Test]
		public void Edit_ThatKeepsTheRuleStack_TokenizesOnlyTheEditedLine()
		{
			var colorizer = CreateTokenizedDocument(out var document, out var keyword);
			document.Insert(document.GetLineByNumber(5).EndOffset, " ");

			Assert.That(ColorOf(colorizer, document.LineCount, "class"), Is.EqualTo(keyword));
			Assert.That(ColorOf(colorizer, 5, "class"), Is.EqualTo(keyword));
			Assert.That(colorizer.TokenizedLineCount, Is.EqualTo(EditedDocumentLines + 1));
		}

		[Test]
		public void InsertedLines_KeepTheTokensOfTheLinesBelow()
		{
			var colorizer = CreateTokenizedDocument(out var document, out var keyword);
			document.Insert(document.GetLineByNumber(5).Offset, "struct B { }\nstruct C { }\n");

			Assert.That(document.LineCount, Is.EqualTo(EditedDocumentLines + 2));
			Assert.That(ColorOf(colorizer, 5, "struct"), Is.EqualTo(keyword));
			Assert.That(ColorOf(colorizer, 6, "struct"), Is.EqualTo(keyword));
			Assert.That(ColorOf(colorizer, 7, "class"), Is.EqualTo(keyword));
			Assert.That(ColorOf(colorizer, document.LineCount, "class"), Is.EqualTo(keyword));
			// The two new lines and the line the insertion started in.
			Assert.That(colorizer.TokenizedLineCount, Is.EqualTo(EditedDocumentLines + 3));
		}

		[Test]
		public void RemovedLines_KeepTheTokensOfTheLinesBelow()
		{
			var colorizer = CreateTokenizedDocument(out var document, out var keyword);
			int start = document.GetLineByNumber(5).Offset;
			document.Remove(start, document.GetLineByNumber(8).Offset - start);

			Assert.That(document.LineCount, Is.EqualTo(EditedDocumentLines - 3));
			Assert.That(ColorOf(colorizer, 5, "class"), Is.EqualTo(keyword));
			Assert.That(ColorOf(colorizer, document.LineCount, "class"), Is.EqualTo(keyword));
			Assert.That(colorizer.TokenizedLineCount, Is.EqualTo(EditedDocumentLines + 1));
		}

		[Test]
		public void Edit_ThatChangesTheRuleStack_ReachesTheLinesBelowAndBack()
		{
			var colorizer = CreateTokenizedDocument(out var document, out var keyword);
			int offset = document.GetLineByNumber(5).Offset;

			document.Insert(offset, "/*");
			WaitForLastLine(colorizer, document, keyword, isKeyword: false);
			Assert.That(ColorOf(colorizer, 4, "class"), Is.EqualTo(keyword));

			document.Remove(offset, 2);
			WaitForLastLine(colorizer, document, keyword, isKeyword: true);
		}

		[Test]
		public void SeparateEdits_BeforeTheNextRender_AreBothTokenized()
		{
			var colorizer = CreateTokenizedDocument(out var document, out var keyword);
			document.Insert(document.GetLineByNumber(150).Offset, "/* ");
			document.Insert(document.GetLineByNumber(5).EndOffset, " ");

			Assert.That(ColorOf(colorizer, 100, "class"), Is.EqualTo(keyword));
			WaitForLastLine(colorizer, document, keyword, isKeyword: false);
			Assert.That(ColorOf(colorizer, 149, "class"), Is.EqualTo(keyword));
		}

		[Test]
		public void OverlongLine_IsNotTokenizedAndHandsTheRuleStackOn()
		{
			// Tokenized, the second line would open a block comment that swallows the third.
			string longLine = "/* " + new string('x', TextMateHighlightingColorizer.MaximumTokenizedLineLength);
			var colorizer = CreateCSharpColorizer("class A { }\n" + longLine + "\nclass B { }", out var textView);
			var document = (TextDocument)textView.Document;
			string keyword = ColorOf(colorizer, 1, "class");

			Assert.That(ColorOf(colorizer, 3, "class"), Is.EqualTo(keyword));
			Assert.That(colorizer.GetTokenColors(2), Is.Empty);
			Assert.That(colorizer.TokenizedLineCount, Is.EqualTo(2));

			// Shortened to the limit, the line is tokenized and its comment reaches the next line.
			var line = document.GetLineByNumber(2);
			document.Remove(line.EndOffset - 3, 3);
			WaitForLastLine(colorizer, document, keyword, isKeyword: false);
			Assert.That(colorizer.GetTokenColors(2), Is.Not.Empty);
		}

		const int LargeDocumentLines = 30000;

		static TextMateHighlightingColorizer CreateLargeDocument(out TextDocument document)
		{
			var text = string.Join("\n", Enumerable.Repeat("class A { }", LargeDocumentLines));
			var colorizer = CreateCSharpColorizer(text, out var textView);
			document = (TextDocument)textView.Document;
			return colorizer;
		}

		[Test]
		public void FarLine_IsTokenizedInTheBackgroundExactlyOnce()
		{
			var colorizer = CreateLargeDocument(out var document);

			// The request itself returns after the render budget, long before the last line.
			colorizer.GetTokenColors(document.LineCount).ToArray();
			Assert.That(colorizer.TokenizedLineCount, Is.LessThan(LargeDocumentLines));

			Assert.That(ColorOf(colorizer, document.LineCount, "class"), Is.Not.Null.And.Not.Empty);
			Assert.That(colorizer.TokenizedLineCount, Is.EqualTo(LargeDocumentLines));
			// The lines near the requested one are cached now.
			Assert.That(colorizer.GetTokenColors(document.LineCount - 500), Is.Not.Empty);
			Assert.That(colorizer.TokenizedLineCount, Is.EqualTo(LargeDocumentLines));
		}

		[Test]
		public void EditAboveARunningBackgroundJob_StillColorsTheTargetFromTheNewText()
		{
			var colorizer = CreateLargeDocument(out var document);
			string keyword = ColorOf(colorizer, 1, "class");

			// Start the job, then open a comment near the top before it can have finished.
			colorizer.GetTokenColors(document.LineCount).ToArray();
			document.Insert(document.GetLineByNumber(200).Offset, "/* ");
			WaitForLastLine(colorizer, document, keyword, isKeyword: false);
			Assert.That(ColorOf(colorizer, 199, "class"), Is.EqualTo(keyword));

			document.Insert(document.GetLineByNumber(document.LineCount - 1).Offset, "*/ ");
			WaitForLastLine(colorizer, document, keyword, isKeyword: true);
		}

		[Test]
		public void EditBelowARunningBackgroundJobsTarget_KeepsItsWork()
		{
			var colorizer = CreateLargeDocument(out var document);
			string keyword = ColorOf(colorizer, 1, "class");

			colorizer.GetTokenColors(LargeDocumentLines / 2).ToArray();
			document.Insert(document.GetLineByNumber(document.LineCount).Offset, "// ");
			Assert.That(ColorOf(colorizer, LargeDocumentLines / 2, "class"), Is.EqualTo(keyword));
			Assert.That(colorizer.TokenizedLineCount, Is.EqualTo(LargeDocumentLines / 2));
		}

		[Test]
		public void BackgroundJob_StopsWhereTheCachedLinesAreStillValid()
		{
			// More lines than one render pass tokenizes, all cached.
			const int count = 1500;
			var text = string.Join("\n", Enumerable.Repeat("class A { }", count));
			var colorizer = CreateCSharpColorizer(text, out var textView);
			var document = (TextDocument)textView.Document;
			string keyword = ColorOf(colorizer, count, "class");
			Assert.That(colorizer.TokenizedLineCount, Is.EqualTo(count));

			// A comment over 400 lines: the job that re-tokenizes them must not go on to the end.
			document.Insert(document.GetLineByNumber(401).Offset, "*/ ");
			document.Insert(document.GetLineByNumber(2).Offset, "/* ");
			// Until the job has passed it, a line keeps its previous tokens.
			var watch = System.Diagnostics.Stopwatch.StartNew();
			while (colorizer.GetTokenColors(400).Any(t => t.Text == "class") && watch.Elapsed < Patience)
				Pump();
			Assert.That(colorizer.GetTokenColors(400), Is.Not.Empty);
			Assert.That(colorizer.GetTokenColors(400).Any(t => t.Text == "class"), Is.False);
			Assert.That(ColorOf(colorizer, 401, "class"), Is.EqualTo(keyword));
			Assert.That(ColorOf(colorizer, count, "class"), Is.EqualTo(keyword));
			Assert.That(colorizer.TokenizedLineCount, Is.EqualTo(count + 400));
		}

		[Test]
		public void Edit_AboveAGapInTheCache_StillReachesTheCachedLinesBeyondIt()
		{
			// The cache holds two islands: the end of the document and its first lines.
			var colorizer = CreateLargeDocument(out var document);
			string keyword = ColorOf(colorizer, document.LineCount, "class");
			Assert.That(ColorOf(colorizer, 3, "class"), Is.EqualTo(keyword));
			int far = document.LineCount - 500;
			Assert.That(ColorOf(colorizer, far, "class"), Is.EqualTo(keyword));
			Assert.That(ColorOf(colorizer, 3, "class"), Is.EqualTo(keyword));
			int tokenizedBefore = colorizer.TokenizedLineCount;

			// The edited island is re-tokenized up to the gap, where nothing can be compared; the
			// island beyond it must not be taken for valid on that account.
			document.Insert(0, "/*");
			Assert.That(colorizer.GetTokenColors(3).Any(t => t.Text == "class"), Is.False);

			var watch = System.Diagnostics.Stopwatch.StartNew();
			while (watch.Elapsed < Patience) {
				var tokens = colorizer.GetTokenColors(far).ToArray();
				if (tokens.Length > 0 && !tokens.Any(t => t.Text == "class"))
					break;
				Pump();
			}
			Assert.That(colorizer.GetTokenColors(far).Any(t => t.Text == "class"), Is.False);
			Assert.That(colorizer.TokenizedLineCount, Is.GreaterThanOrEqualTo(tokenizedBefore + far));
		}

		[Test]
		public void Dispose_WhileABackgroundJobRuns_DeliversNothingMore()
		{
			var colorizer = CreateLargeDocument(out var document);
			colorizer.GetTokenColors(document.LineCount).ToArray();
			colorizer.Dispose();
			for (int i = 0; i < 50; i++)
				Pump();
			Assert.That(colorizer.GetTokenColors(1), Is.Not.Null);
		}

		// TokenizeLine leaves the line at once, as if the time limit had passed, until SlowCalls calls were made.
		class SlowGrammar : System.Reflection.DispatchProxy
		{
			public IGrammar Grammar;
			public int SlowCalls, Calls;

			protected override object Invoke(System.Reflection.MethodInfo method, object[] arguments)
			{
				if (method.Name == nameof(IGrammar.TokenizeLine) && arguments.Length == 3)
					arguments[2] = ++Calls <= SlowCalls ? TimeSpan.Zero : TimeSpan.FromSeconds(10);
				return method.Invoke(Grammar, arguments);
			}
		}

		[Test]
		public void AGrammarThatStartsSlowly_ColorsAfterAPause()
		{
			var options = new RegistryOptions(ThemeName.DarkPlus);
			var registry = new Registry(options);
			var grammar = System.Reflection.DispatchProxy.Create<IGrammar, SlowGrammar>();
			var slow = (SlowGrammar)(object)grammar;
			slow.Grammar = registry.LoadGrammar(options.GetScopeByExtension(".cs"));
			slow.SlowCalls = 7;
			var textView = new TextView { Document = new TextDocument("class A { }") };
			var colorizer = new TextMateHighlightingColorizer(textView.Document, textView, grammar, registry.GetTheme());
			textView.LineTransformers.Add(colorizer);
			Exception failure = null;
			colorizer.Failed += (_, e) => failure = e.Exception;

			var watch = System.Diagnostics.Stopwatch.StartNew();
			Assert.That(ColorOf(colorizer, 1, "class"), Is.Not.Null.And.Not.Empty);

			Assert.That(failure, Is.Null);
			Assert.That(watch.Elapsed, Is.GreaterThan(TimeSpan.FromSeconds(0.9)));
			Assert.That(slow.Calls, Is.EqualTo(8));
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
