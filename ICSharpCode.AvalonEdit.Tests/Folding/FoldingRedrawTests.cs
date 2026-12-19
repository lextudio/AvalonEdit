// Copyright (c) 2025 AlphaSierraPapa for the SharpDevelop Team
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

using System.Linq;
using System.Text;
using System.Windows;
using System.Windows.Media;
using ICSharpCode.AvalonEdit.Document;
using ICSharpCode.AvalonEdit.Editing;
using ICSharpCode.AvalonEdit.Rendering;
using NUnit.Framework;

namespace ICSharpCode.AvalonEdit.Folding
{
	/// <summary>
	/// Which lines of the view an edit builds again when the document has folding sections. Typing in a section
	/// used to rebuild every line of every section around the caret.
	/// </summary>
	[TestFixture]
	public class FoldingRedrawTests
	{
		static readonly Size LayoutSize = new(400, 400);

		static (TextView View, TextDocument Document, FoldingManager Manager) CreateLayoutedView(int lineCount)
		{
			var text = new StringBuilder();
			for (int i = 1; i <= lineCount; i++)
				text.Append("line ").Append(i).Append('\n');
			var textArea = new TextArea { Document = new TextDocument(text.ToString()) };
			var manager = FoldingManager.Install(textArea);
			Layout(textArea.TextView);
			return (textArea.TextView, textArea.Document, manager);
		}

		static void Layout(TextView textView)
		{
			textView.Measure(LayoutSize);
			textView.Arrange(new Rect(LayoutSize));
		}

		static FoldingSection Fold(FoldingManager manager, TextDocument document, int firstLine, int lastLine)
		{
			return manager.CreateFolding(document.GetLineByNumber(firstLine).Offset, document.GetLineByNumber(lastLine).EndOffset);
		}

		[Test]
		public void TypingInAnOpenSection_BuildsOnlyTheChangedLineAgain()
		{
			var (view, document, manager) = CreateLayoutedView(10);
			var outer = Fold(manager, document, 1, 10);
			var inner = Fold(manager, document, 3, 8);
			Layout(view);
			var before = Enumerable.Range(1, 10).ToDictionary(number => number, number => view.GetVisualLine(number));
			Assert.That(before.Values, Has.None.Null);
			int outerLength = outer.Length, innerLength = inner.Length;

			document.Insert(document.GetLineByNumber(5).Offset + 2, "x");

			// The sections follow the text ...
			Assert.That(outer.Length, Is.EqualTo(outerLength + 1));
			Assert.That(inner.Length, Is.EqualTo(innerLength + 1));
			// ... and only the line that changed has to be built again.
			Assert.That(view.GetVisualLine(5), Is.Null);
			foreach (int number in Enumerable.Range(1, 10).Where(number => number != 5))
				Assert.That(view.GetVisualLine(number), Is.SameAs(before[number]), "line " + number);
		}

		[Test]
		public void ResizingASectionByHand_StillBuildsItsLinesAgain()
		{
			var (view, document, manager) = CreateLayoutedView(10);
			var section = Fold(manager, document, 3, 8);
			Layout(view);
			Assert.That(view.GetVisualLine(4), Is.Not.Null);

			section.Length -= 1;

			Assert.That(view.GetVisualLine(4), Is.Null);
			Assert.That(view.GetVisualLine(9), Is.Not.Null);
		}

		static (TextArea Area, TextDocument Document, FoldingManager Manager) CreateLayoutedArea(int lineCount)
		{
			var text = new StringBuilder();
			for (int i = 1; i <= lineCount; i++)
				text.Append("line ").Append(i).Append('\n');
			var textArea = new TextArea { Document = new TextDocument(text.ToString()) };
			var manager = FoldingManager.Install(textArea);
			Layout(textArea.TextView);
			return (textArea, textArea.Document, manager);
		}

		static object[] Markers(TextArea textArea)
		{
			var margin = textArea.LeftMargins.OfType<FoldingMargin>().Single();
			return Enumerable.Range(0, VisualTreeHelper.GetChildrenCount(margin)).Select(i => (object)VisualTreeHelper.GetChild(margin, i)).ToArray();
		}

		[Test]
		public void TypingKeepsTheFoldingMarkers()
		{
			var (area, document, manager) = CreateLayoutedArea(10);
			Fold(manager, document, 1, 10);
			Fold(manager, document, 3, 8);
			Layout(area.TextView);
			var before = Markers(area);
			Assert.That(before, Has.Length.EqualTo(2));

			document.Insert(document.GetLineByNumber(5).Offset + 2, "x");
			Layout(area.TextView);

			var after = Markers(area);
			Assert.That(after, Has.Length.EqualTo(2));
			Assert.That(after[0], Is.SameAs(before[0]));
			Assert.That(after[1], Is.SameAs(before[1]));
		}

		[Test]
		public void RemovingASection_RemovesOnlyItsMarker()
		{
			var (area, document, manager) = CreateLayoutedArea(10);
			var outer = Fold(manager, document, 1, 10);
			var inner = Fold(manager, document, 3, 8);
			Layout(area.TextView);
			var before = Markers(area);

			manager.RemoveFolding(inner);
			Layout(area.TextView);

			var after = Markers(area);
			Assert.That(after, Has.Length.EqualTo(1));
			Assert.That(after[0], Is.SameAs(before[0]));
			Assert.That(((FoldingMarginMarker)after[0]).FoldingSection, Is.SameAs(outer));
			Assert.That(VisualTreeHelper.GetParent((DependencyObject)before[1]), Is.Null);
		}

		// A folded section is still redrawn when the text inside it changes; no test lays out a folded line, since
		// its placeholder element needs native text shaping, which a headless run (dotnet test, CI) does not have.
	}
}
