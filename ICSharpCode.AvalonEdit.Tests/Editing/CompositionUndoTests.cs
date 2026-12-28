// Copyright (c) 2014 AlphaSierraPapa for the SharpDevelop Team
//
// Permission is hereby granted, free of charge, to any person obtaining a copy of this
// software and associated documentation files (the "Software"), to deal in the Software
// without restriction, including without limitation the rights to use, copy, modify, merge,
// publish, distribute, sublicense, and/or sell copies of the Software, and to permit persons
// to whom the Software is furnished to do so, subject to the following conditions:
//
// The above copyright notice and this permission notice shall be included in all copies or
// substantial portions of the Software.
//
// THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR IMPLIED,
// INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY, FITNESS FOR A PARTICULAR
// PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE AUTHORS OR COPYRIGHT HOLDERS BE LIABLE
// FOR ANY CLAIM, DAMAGES OR OTHER LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR
// OTHERWISE, ARISING FROM, OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER
// DEALINGS IN THE SOFTWARE.

using System.Collections.Generic;

using ICSharpCode.AvalonEdit.Document;

using LeXtudio.UI.Text.Core;

using NUnit.Framework;

namespace ICSharpCode.AvalonEdit.Editing
{
	/// <summary>A host types the composed text (a phone, a browser page), or the text area takes it from TextCore (macOS, Linux).</summary>
	[TestFixture(true)]
	[TestFixture(false)]
	public class CompositionUndoTests
	{
		readonly bool byHost;
		TextArea textArea;
		CoreTextEditContext context;
		string composed;

		public CompositionUndoTests(bool byHost)
		{
			this.byHost = byHost;
		}

		TextDocument Document => textArea.Document;
		UndoStack UndoStack => textArea.Document.UndoStack;

		[SetUp]
		public void SetUp()
		{
			textArea = new TextArea { Document = new TextDocument("ab\ncd") };
			textArea.Caret.Offset = 1;
			composed = "";
			context = CoreTextServicesManager.GetForCurrentView().CreateEditContext();
			new MacImeSupport(textArea).Connect(context);
		}

		[TearDown]
		public void TearDown() => context.Dispose();

		void Start()
		{
			composed = "";
			if (!byHost)
				context.RaiseCompositionStarted();
		}

		// The composed text ends at the caret.
		void Compose(params string[] texts)
		{
			foreach (string text in texts) {
				if (byHost) {
					int same = 0;
					while (same < composed.Length && same < text.Length && composed[same] == text[same])
						same++;
					for (int i = composed.Length; i > same; i--)
						Document.Remove(textArea.Caret.Offset - 1, 1);
					foreach (char c in text.Substring(same))
						textArea.PerformTextInput(c.ToString());
					((ICoreTextCompositionTarget)textArea).SetComposition(text.Length);
				} else {
					ISegment selection = textArea.Selection.SurroundingSegment;
					var args = new CoreTextTextUpdatingEventArgs(text);
					args.Range = new CoreTextRange(selection?.Offset ?? textArea.Caret.Offset - composed.Length, selection?.EndOffset ?? textArea.Caret.Offset);
					args.NewSelection = new CoreTextRange(args.Range.StartCaretPosition + text.Length, args.Range.StartCaretPosition + text.Length);
					context.RaiseTextUpdating(args);
				}
				composed = text;
			}
		}

		void End()
		{
			if (byHost)
				((ICoreTextCompositionTarget)textArea).SetComposition(0);
			else
				context.RaiseCompositionCompleted();
		}

		string Undo()
		{
			UndoStack.Undo();
			return Document.Text;
		}

		string Redo()
		{
			UndoStack.Redo();
			return Document.Text;
		}

		[Test]
		public void ACompositionIsOneStep()
		{
			textArea.PerformTextInput("x");
			Start();
			Compose("z", "zh", "zho", "zhon", "zhong", "\u4e2d");
			End();
			textArea.PerformTextInput("y");
			Assert.That(Document.Text, Is.EqualTo("ax\u4e2dyb\ncd"));
			Assert.That(Undo(), Is.EqualTo("ax\u4e2db\ncd"));
			Assert.That(Undo(), Is.EqualTo("axb\ncd"));
			Assert.That(textArea.Caret.Offset, Is.EqualTo(2));
			Assert.That(Undo(), Is.EqualTo("ab\ncd"));
			Assert.That(UndoStack.CanUndo, Is.False);
			Assert.That(UndoStack.IsOriginalFile, Is.True);
			Assert.That(Redo(), Is.EqualTo("axb\ncd"));
			Assert.That(Redo(), Is.EqualTo("ax\u4e2db\ncd"));
			Assert.That(Redo(), Is.EqualTo("ax\u4e2dyb\ncd"));
		}

		[Test]
		public void ComposedTextThatReplacesASelectionIsNotSelected()
		{
			textArea.Selection = Selection.Create(textArea, 0, 2);
			textArea.Caret.Offset = 2;
			Start();
			Compose("n", "ni", "\u4f60");
			End();
			Assert.That(textArea.Selection.IsEmpty, Is.True);
			Assert.That(textArea.Caret.Offset, Is.EqualTo(1));
			textArea.PerformTextInput("7");
			Assert.That(Document.Text, Is.EqualTo("\u4f607\ncd"));
		}

		[Test]
		public void TextCommittedAfterAClickElsewhereLeavesTheCaretThere()
		{
			if (byHost)
				Assert.Ignore("A host types at the caret.");
			Start();
			Compose("n");
			textArea.Caret.Offset = 5;
			var args = new CoreTextTextUpdatingEventArgs("\u4f60");
			args.Range = new CoreTextRange(1, 2);
			args.NewSelection = new CoreTextRange(2, 2);
			context.RaiseTextUpdating(args);
			End();
			Assert.That(Document.Text, Is.EqualTo("a\u4f60b\ncd"));
			Assert.That(textArea.Caret.Offset, Is.EqualTo(5));
			Assert.That(textArea.Selection.IsEmpty, Is.True);
		}

		[Test]
		public void UndoDuringACompositionKeepsTheTextBehindIt()
		{
			if (byHost)
				Assert.Ignore("A host types at the caret.");
			Start();
			Compose("n");
			Assert.That(Undo(), Is.EqualTo("ab\ncd"));
			foreach (string text in new[] { "ni", "\u4f60" }) {
				var args = new CoreTextTextUpdatingEventArgs(text);
				args.Range = new CoreTextRange(1, text == "ni" ? 2 : 3);
				args.NewSelection = new CoreTextRange(1 + text.Length, 1 + text.Length);
				context.RaiseTextUpdating(args);
			}
			End();
			Assert.That(Document.Text, Is.EqualTo("a\u4f60b\ncd"));
			Assert.That(textArea.Caret.Offset, Is.EqualTo(2));
		}

		[Test]
		public void TwoCompositionsAreTwoSteps()
		{
			Start();
			Compose("n", "ni", "\u4f60");
			End();
			Start();
			Compose("h", "ha", "hao", "\u597d");
			End();
			Assert.That(Undo(), Is.EqualTo("a\u4f60b\ncd"));
			Assert.That(Undo(), Is.EqualTo("ab\ncd"));
			Assert.That(UndoStack.CanUndo, Is.False);
		}

		[Test]
		public void TheFirstTextMayHaveSeveralCharacters()
		{
			textArea.PerformTextInput("x");
			Start();
			Compose("nihao", "\u4f60\u597d");
			End();
			Assert.That(Undo(), Is.EqualTo("axb\ncd"));
			Assert.That(Undo(), Is.EqualTo("ab\ncd"));
			Assert.That(UndoStack.CanUndo, Is.False);
		}

		[Test]
		public void ADroppedCompositionIsNoStep()
		{
			Start();
			Compose("q", "qu", "");
			End();
			Assert.That(Document.Text, Is.EqualTo("ab\ncd"));
			Assert.That(UndoStack.CanUndo, Is.False);
			Assert.That(UndoStack.IsOriginalFile, Is.True);
		}

		[Test]
		public void ADroppedCompositionLeavesTheStepsBefore()
		{
			textArea.PerformTextInput("x");
			UndoStack.MarkAsOriginalFile();
			textArea.PerformTextInput("y");
			Start();
			Compose("q", "qu", "");
			End();
			Assert.That(UndoStack.IsOriginalFile, Is.False);
			Assert.That(Undo(), Is.EqualTo("axb\ncd"));
			Assert.That(UndoStack.IsOriginalFile, Is.True);
			Assert.That(Undo(), Is.EqualTo("ab\ncd"));
		}

		[Test]
		public void AReplacedSelectionComesBackInTheSameStep()
		{
			textArea.PerformTextInput("foo");
			textArea.Selection = Selection.Create(textArea, 1, 4);
			textArea.Caret.Offset = 4;
			Start();
			Compose("z", "zh", "\u4e2d");
			End();
			Assert.That(Document.Text, Is.EqualTo("a\u4e2db\ncd"));
			Assert.That(Undo(), Is.EqualTo("afoob\ncd"));
			Assert.That(Undo(), Is.EqualTo("ab\ncd"));
		}

		[Test]
		public void ADroppedCompositionThatReplacedASelectionIsAStep()
		{
			textArea.Selection = Selection.Create(textArea, 1, 2);
			textArea.Caret.Offset = 2;
			Start();
			Compose("z", "zh", "");
			End();
			Assert.That(Document.Text, Is.EqualTo("a\ncd"));
			Assert.That(UndoStack.IsOriginalFile, Is.False);
			Assert.That(Undo(), Is.EqualTo("ab\ncd"));
			Assert.That(UndoStack.CanUndo, Is.False);
			Assert.That(UndoStack.IsOriginalFile, Is.True);
		}

		// Before the composed text, right after it, and in another line.
		[TestCase(0)]
		[TestCase(3)]
		[TestCase(5)]
		public void AChangeBySomethingElseStaysAStepOfItsOwn(int offset)
		{
			Start();
			Compose("z", "zh");
			int caret = textArea.Caret.Offset;
			Document.Insert(offset, "123");
			textArea.Caret.Offset = offset == 0 ? caret + 3 : caret;
			Compose("zho", "\u4e2d");
			End();
			string changed = "azhb\ncd".Insert(offset, "123");
			Assert.That(Document.Text, Is.EqualTo(changed.Replace("zh", "\u4e2d")));
			Assert.That(Undo(), Is.EqualTo(changed));
			Assert.That(Undo(), Is.EqualTo("azhb\ncd"));
			Assert.That(Undo(), Is.EqualTo("ab\ncd"));
			Assert.That(UndoStack.CanUndo, Is.False);
		}

		[Test]
		public void TheSavedStateCanBeReachedAgain()
		{
			Start();
			Compose("z", "zh");
			UndoStack.MarkAsOriginalFile();
			Compose("zho", "\u4e2d");
			End();
			Assert.That(UndoStack.IsOriginalFile, Is.False);
			Assert.That(Undo(), Is.EqualTo("azhb\ncd"));
			Assert.That(UndoStack.IsOriginalFile, Is.True);
			Assert.That(Undo(), Is.EqualTo("ab\ncd"));
			Assert.That(UndoStack.IsOriginalFile, Is.False);
		}

		[Test]
		public void ACompositionDroppedAfterASaveIsNotTheSavedState()
		{
			Start();
			Compose("z", "zh");
			UndoStack.MarkAsOriginalFile();
			Compose("zho", "");
			End();
			Assert.That(Document.Text, Is.EqualTo("ab\ncd"));
			Assert.That(UndoStack.IsOriginalFile, Is.False);
			Assert.That(Undo(), Is.EqualTo("azhb\ncd"));
			Assert.That(UndoStack.IsOriginalFile, Is.True);
		}

		[Test]
		public void UndoDuringACompositionTakesItAway()
		{
			textArea.PerformTextInput("x");
			Start();
			Compose("z", "zh");
			Assert.That(Undo(), Is.EqualTo("axb\ncd"));
			End();
			Assert.That(Redo(), Is.EqualTo("axzhb\ncd"));
			Undo();
			Start();
			Compose("n", "\u4f60");
			End();
			Assert.That(Undo(), Is.EqualTo("axb\ncd"));
			Assert.That(Undo(), Is.EqualTo("ab\ncd"));
		}

		[Test]
		public void AnotherDocumentDuringACompositionIsLeftAlone()
		{
			TextDocument first = Document;
			Start();
			Compose("z", "zh");
			textArea.Document = new TextDocument("other");
			textArea.Document.Insert(0, "1");
			End();
			Assert.That(Undo(), Is.EqualTo("other"));
			first.UndoStack.Undo();
			Assert.That(first.Text, Is.EqualTo("ab\ncd"));
		}

		[Test]
		public void AnOpenUndoGroupStaysAsItIs()
		{
			UndoStack.StartUndoGroup();
			Document.Insert(0, "1");
			Start();
			Compose("z", "zh", "");
			End();
			Document.Insert(0, "2");
			UndoStack.EndUndoGroup();
			Assert.That(Undo(), Is.EqualTo("ab\ncd"));
			Assert.That(UndoStack.CanUndo, Is.False);
		}

		[Test]
		public void AShortUndoStackIsNoProblem([Values(0, 1, 2)] int limit)
		{
			UndoStack.SizeLimit = limit;
			textArea.PerformTextInput("x");
			Start();
			Compose("z", "zh", "zho", "\u4e2d");
			End();
			Start();
			Compose("q", "");
			End();
			Assert.That(Document.Text, Is.EqualTo("ax\u4e2db\ncd"));
			while (UndoStack.CanUndo)
				Undo();
		}

		[Test]
		public void EveryChangeIsStillReported()
		{
			string copy = Document.Text;
			var texts = new List<string>();
			Document.Changed += (sender, e) => {
				copy = copy.Remove(e.Offset, e.RemovalLength).Insert(e.Offset, e.InsertedText.Text);
				texts.Add(copy);
			};
			Start();
			Compose("z", "zh", "\u4e2d");
			End();
			Assert.That(texts, Has.Member("azb\ncd").And.Member("azhb\ncd"));
			Undo();
			Redo();
			Assert.That(copy, Is.EqualTo(Document.Text));
			Assert.That(copy, Is.EqualTo("a\u4e2db\ncd"));
		}
	}
}
