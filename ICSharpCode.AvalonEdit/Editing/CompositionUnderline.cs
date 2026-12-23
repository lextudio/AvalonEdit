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

using System.Windows;
using System.Windows.Media;

using ICSharpCode.AvalonEdit.Document;
using ICSharpCode.AvalonEdit.Rendering;

namespace ICSharpCode.AvalonEdit.Editing
{
	/// <summary>
	/// Underlines the text that an input method is composing, as the platform's own text boxes do. The text is already in
	/// the document; the line shows that it may still change.
	/// </summary>
	sealed class CompositionUnderline : IBackgroundRenderer
	{
		readonly TextArea textArea;
		// Follows the text when something else changes the document before it.
		AnchorSegment segment;
		// The document of the segment: the text area can get another one during a composition.
		TextDocument document;

		public CompositionUnderline(TextArea textArea)
		{
			this.textArea = textArea;
		}

		/// <summary>The underlined text, or null.</summary>
		public ISegment Segment {
			get { return segment; }
		}

		// The text view redraws this layer whenever it is invalidated, the text layer only when it scrolls.
		public KnownLayer Layer {
			get { return KnownLayer.Background; }
		}

		/// <summary>Underlines this text instead of the text before; a length of 0 underlines nothing.</summary>
		public void Show(int offset, int length)
		{
			TextView textView = textArea.TextView;
			bool wasShown = segment != null;
			document = textArea.Document;
			segment = document != null && length > 0 && offset >= 0 && offset + length <= document.TextLength
				? new AnchorSegment(document, offset, length)
				: null;
			if (segment != null && !wasShown)
				textView.BackgroundRenderers.Add(this);
			else if (segment == null && wasShown)
				textView.BackgroundRenderers.Remove(this);
			else if (segment != null)
				textView.InvalidateLayer(Layer);
		}

		public void Draw(TextView textView, DrawingContext drawingContext)
		{
			if (segment == null || !textView.VisualLinesValid || textView.Document != document)
				return;
			var brush = textArea.Foreground;
			foreach (Rect rect in BackgroundGeometryBuilder.GetRectsForSegment(textView, segment)) {
				if (rect.Width > 0)
					drawingContext.DrawRectangle(brush, null, new Rect(rect.X, rect.Bottom - 1, rect.Width, 1));
			}
		}
	}
}
