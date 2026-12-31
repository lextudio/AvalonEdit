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

using NUnit.Framework;

namespace ICSharpCode.AvalonEdit.Editing
{
	/// <summary>The text composed by a Windows input method is shown in the document.</summary>
	[TestFixture]
	public class InlineCompositionTests
	{
		TextArea textArea;
		InlineComposition composition;
		List<string> typed;

		[SetUp]
		public void SetUp()
		{
			textArea = new TextArea { Document = new TextDocument("ab\ncd") };
			textArea.Caret.Offset = 1;
			composition = new InlineComposition(textArea);
			typed = new List<string>();
			textArea.TextEntered += (sender, e) => typed.Add(e.Text);
		}

		string Text => textArea.Document.Text;
		UndoStack UndoStack => textArea.Document.UndoStack;

		void Compose(params string[] texts)
		{
			foreach (string text in texts)
				composition.Update(text, text.Length);
		}

		[Test]
		public void TheTextBehindTheCaretMovesAside()
		{
			Compose("n", "ni", "ni'hao");
			Assert.That(Text, Is.EqualTo("ani'haob\ncd"));
			Assert.That((composition.Segment.Offset, composition.Segment.Length), Is.EqualTo((1, 6)));
			Assert.That(textArea.Caret.Offset, Is.EqualTo(7));
			composition.Update("ni'hao", 2);
			Assert.That(textArea.Caret.Offset, Is.EqualTo(3));
			Assert.That(textArea.TextView.BackgroundRenderers, Has.Some.InstanceOf<CompositionUnderline>());
			Assert.That(typed, Is.Empty);
		}

		[Test]
		public void AcceptedTextIsTypedOnceAndIsOneStep()
		{
			Compose("n", "ni", "ni'hao");
			composition.Accept("\u4f60\u597d");
			composition.Drop();
			Assert.That(Text, Is.EqualTo("a\u4f60\u597db\ncd"));
			Assert.That(textArea.Caret.Offset, Is.EqualTo(3));
			Assert.That(typed, Is.EqualTo(new[] { "\u4f60\u597d" }));
			Assert.That(composition.Segment, Is.Null);
			Assert.That(textArea.TextView.BackgroundRenderers, Has.None.InstanceOf<CompositionUnderline>());
			UndoStack.Undo();
			Assert.That(Text, Is.EqualTo("ab\ncd"));
			Assert.That(UndoStack.CanUndo, Is.False);
		}

		[Test]
		public void TextCanBeAcceptedWithoutAComposition()
		{
			composition.Accept("\uff0c");
			Assert.That(Text, Is.EqualTo("a\uff0cb\ncd"));
			Assert.That(typed, Is.EqualTo(new[] { "\uff0c" }));
		}

		[Test]
		public void ADroppedCompositionLeavesNothing()
		{
			Compose("n", "ni", "");
			composition.Drop();
			Assert.That(Text, Is.EqualTo("ab\ncd"));
			Assert.That(textArea.Caret.Offset, Is.EqualTo(1));
			Assert.That(UndoStack.CanUndo, Is.False);
			Assert.That(UndoStack.IsOriginalFile, Is.True);
		}

		[Test]
		public void AReplacedSelectionComesBackInTheSameStep()
		{
			textArea.Selection = Selection.Create(textArea, 0, 2);
			textArea.Caret.Offset = 2;
			Compose("n", "ni");
			Assert.That(Text, Is.EqualTo("ni\ncd"));
			composition.Accept("\u4f60");
			Assert.That(Text, Is.EqualTo("\u4f60\ncd"));
			Assert.That(textArea.Selection.IsEmpty, Is.True);
			UndoStack.Undo();
			Assert.That(Text, Is.EqualTo("ab\ncd"));
			Assert.That(UndoStack.CanUndo, Is.False);
		}

		[Test]
		public void AClickElsewhereLeavesTheTextWhereItWasComposed()
		{
			int left = 0;
			composition.CaretLeft += delegate { left++; };
			Compose("n", "ni");
			Assert.That(left, Is.Zero);
			textArea.Caret.Offset = 6;
			Assert.That(left, Is.EqualTo(1));
			composition.Accept("\u4f60");
			Assert.That(Text, Is.EqualTo("a\u4f60b\ncd"));
			Assert.That(textArea.Caret.Offset, Is.EqualTo(5));
			Assert.That(composition.Segment, Is.Null);
		}

		[Test]
		public void AChangeBeforeTheTextMovesIt()
		{
			Compose("n");
			textArea.Document.Insert(0, "123");
			Compose("ni");
			Assert.That(Text, Is.EqualTo("123anib\ncd"));
			composition.Accept("\u4f60");
			Assert.That(Text, Is.EqualTo("123a\u4f60b\ncd"));
		}

		[Test]
		public void AnotherDocumentEndsTheComposition()
		{
			TextDocument first = textArea.Document;
			Compose("ni");
			textArea.Document = new TextDocument("xy");
			Assert.That(composition.Segment, Is.Null);
			composition.Accept("\u4f60");
			Assert.That(Text, Is.EqualTo("\u4f60xy"));
			Assert.That(first.Text, Is.EqualTo("anib\ncd"));
		}

		[Test]
		public void AcceptedTextGoesIntoEveryLineOfARectangle()
		{
			textArea.Selection = new RectangleSelection(textArea, new TextViewPosition(1, 2, 1), new TextViewPosition(2, 2, 1));
			textArea.Caret.Offset = 4;
			Compose("n", "ni");
			composition.Accept("\u4f60");
			Assert.That(Text, Is.EqualTo("a\u4f60b\nc\u4f60d"));
		}
	}
}
