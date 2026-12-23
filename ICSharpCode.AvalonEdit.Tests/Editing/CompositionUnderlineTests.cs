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

using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Media;

using ICSharpCode.AvalonEdit.Document;
using ICSharpCode.AvalonEdit.Rendering;

using LeXtudio.UI.Text.Core;

using NUnit.Framework;

namespace ICSharpCode.AvalonEdit.Editing
{
	[TestFixture]
	public class CompositionUnderlineTests
	{
		TextArea textArea;
		MacImeSupport ime;
		CoreTextEditContext context;

		[SetUp]
		public void SetUp()
		{
			textArea = new TextArea { Document = new TextDocument("ab\ncd") };
			textArea.Caret.Offset = 1;
			ime = new MacImeSupport(textArea);
			context = CoreTextServicesManager.GetForCurrentView().CreateEditContext();
			ime.Connect(context);
		}

		[TearDown]
		public void TearDown() => context.Dispose();

		// What the input method does with the range from start to end.
		void Compose(string text, int start, int end)
		{
			var args = new CoreTextTextUpdatingEventArgs(text);
			args.Range.StartCaretPosition = start;
			args.Range.EndCaretPosition = end;
			args.NewSelection.StartCaretPosition = args.NewSelection.EndCaretPosition = start + text.Length;
			context.RaiseTextUpdating(args);
		}

		(int, int)? Composed => ime.ComposedText is { } segment ? (segment.Offset, segment.Length) : null;

		[Test]
		public void ComposedTextIsUnderlinedUntilItIsAccepted()
		{
			context.RaiseCompositionStarted();
			Compose("ni", 1, 1);
			Assert.That(Composed, Is.EqualTo((1, 2)));
			Compose("nihao", 1, 3);
			Assert.That(Composed, Is.EqualTo((1, 5)));
			Compose("\u4f60\u597d", 1, 6);
			context.RaiseCompositionCompleted();
			Assert.That(Composed, Is.Null);
			Assert.That(textArea.Document.Text, Is.EqualTo("a\u4f60\u597db\ncd"));
			Assert.That(textArea.TextView.BackgroundRenderers, Has.None.InstanceOf<CompositionUnderline>());
		}

		[Test]
		public void TextWithoutACompositionIsNotUnderlined()
		{
			Compose("x", 1, 1);
			Assert.That(textArea.Document.Text, Is.EqualTo("axb\ncd"));
			Assert.That(Composed, Is.Null);
		}

		[Test]
		public void ACancelledCompositionLeavesNoUnderline()
		{
			context.RaiseCompositionStarted();
			Compose("ni", 1, 1);
			Compose("", 1, 3);
			Assert.That(Composed, Is.Null);
			context.RaiseCompositionCompleted();
			Assert.That(textArea.Document.Text, Is.EqualTo("ab\ncd"));
		}

		[Test]
		public void TheUnderlineFollowsTheText()
		{
			context.RaiseCompositionStarted();
			Compose("ni", 4, 4);
			textArea.Document.Insert(0, "123");
			Assert.That(Composed, Is.EqualTo((7, 2)));
		}

		[Test]
		public void AHostUnderlinesTheTextBeforeTheCaret()
		{
			var target = (ICoreTextCompositionTarget)textArea;
			textArea.PerformTextInput("ni");
			target.SetComposition(2);
			Assert.That((textArea.HostComposedText.Offset, textArea.HostComposedText.Length), Is.EqualTo((1, 2)));
			target.SetComposition(9);
			Assert.That((textArea.HostComposedText.Offset, textArea.HostComposedText.Length), Is.EqualTo((0, 3)));
			target.SetComposition(0);
			Assert.That(textArea.HostComposedText, Is.Null);
			Assert.That(textArea.TextView.BackgroundRenderers, Has.None.InstanceOf<CompositionUnderline>());
		}

		DrawingGroup Draw(CompositionUnderline underline)
		{
			textArea.TextView.Measure(new Size(400, 200));
			textArea.TextView.Arrange(new Rect(0, 0, 400, 200));
			textArea.TextView.EnsureVisualLines();
			var visual = new DrawingVisual();
			using (DrawingContext drawingContext = visual.RenderOpen())
				underline.Draw(textArea.TextView, drawingContext);
			return visual.Drawing;
		}

		void UpdateView()
		{
			textArea.TextView.Measure(new Size(400, 200));
			textArea.TextView.Arrange(new Rect(0, 0, 400, 200));
		}

		// The lines that the text view shows now, itself or in one of its layers.
		List<Rect> ShownLines()
		{
			var lines = new List<Rect>();
			void Add(DrawingGroup group)
			{
				foreach (Drawing drawing in group.Children) {
					if (drawing is DrawingGroup child)
						Add(child);
					else if (drawing is GeometryDrawing geometry && geometry.Pen == null && Math.Abs(geometry.Bounds.Height - 1) < 0.01)
						lines.Add(geometry.Bounds);
				}
			}
			var visuals = new List<Visual> { textArea.TextView };
			visuals.AddRange(textArea.TextView.Layers.Cast<Visual>());
			foreach (Visual visual in visuals) {
				if (VisualTreeHelper.GetDrawing(visual) is { } drawing)
					Add(drawing);
			}
			return lines;
		}

		[Test]
		public void ATextViewThatIsAlreadyShownDrawsTheLine()
		{
			var target = (ICoreTextCompositionTarget)textArea;
			UpdateView();
			textArea.PerformTextInput("ni");
			target.SetComposition(2);
			UpdateView();
			Assert.That(ShownLines(), Has.Count.EqualTo(1));
			double width = ShownLines()[0].Width;
			textArea.PerformTextInput("hao");
			target.SetComposition(5);
			UpdateView();
			Assert.That(ShownLines(), Has.Count.EqualTo(1));
			Assert.That(ShownLines()[0].Width, Is.GreaterThan(width));
			target.SetComposition(0);
			UpdateView();
			Assert.That(ShownLines(), Is.Empty);
		}

		// The new document ends before the composed text, or has other text at its place.
		[TestCase("ab")]
		[TestCase("0123456789012345678901234567890123456789012345678901234567890")]
		public void AnotherDocumentDuringACompositionGetsNoLine(string text)
		{
			textArea.Document = new TextDocument(new string('x', 50));
			var underline = new CompositionUnderline(textArea);
			underline.Show(40, 5);
			Assert.That(Draw(underline).Bounds.IsEmpty, Is.False);
			textArea.Document = new TextDocument(text);
			DrawingGroup drawing = Draw(underline);
			Assert.That(drawing == null || drawing.Bounds.IsEmpty, Is.True);
			underline.Show(0, 0);
			Assert.That(textArea.TextView.BackgroundRenderers, Has.None.InstanceOf<CompositionUnderline>());
		}

		[Test]
		public void TheLineIsDrawnUnderTheComposedTextOnly()
		{
			var underline = new CompositionUnderline(textArea);
			underline.Show(1, 1);
			Rect line = Draw(underline).Bounds;
			TextView textView = textArea.TextView;
			VisualLine visualLine = textView.VisualLines[0];
			Assert.That(line.Height, Is.EqualTo(1).Within(0.01));
			Assert.That(line.Bottom, Is.EqualTo(visualLine.Height).Within(1));
			Assert.That(line.Left, Is.EqualTo(visualLine.GetVisualPosition(1, VisualYPosition.LineTop).X).Within(1));
			Assert.That(line.Right, Is.EqualTo(visualLine.GetVisualPosition(2, VisualYPosition.LineTop).X).Within(1));
		}
	}
}
