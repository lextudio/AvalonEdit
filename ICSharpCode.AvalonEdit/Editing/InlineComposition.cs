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

using ICSharpCode.AvalonEdit.Document;

namespace ICSharpCode.AvalonEdit.Editing
{
	/// <summary>
	/// Shows the text that a Windows input method is composing in the document, underlined and in the font and colours of the
	/// editor. The composition window of Windows is a white box over the text behind the caret and over the edge of the editor.
	/// </summary>
	/// <remarks>
	/// The composed text is not typed: TextEntering and TextEntered are raised for the accepted text only.
	/// </remarks>
	sealed class InlineComposition
	{
		readonly TextArea textArea;
		readonly CompositionUnderline underline;
		readonly CompositionUndo undo;
		TextDocument document;
		// Where the text is to go; its length is 0 while there is none.
		AnchorSegment segment;
		// A rectangular selection: the composed text is shown in one of its lines, the accepted text goes into all.
		RectangleSelection rectangle;
		// The caret before the composition; it can be behind the end of the line.
		TextViewPosition caretBefore;
		// The undo step that took the selected text out.
		IUndoableOperation removedSelection;
		bool isUpdating;

		public InlineComposition(TextArea textArea)
		{
			this.textArea = textArea;
			underline = new CompositionUnderline(textArea);
			undo = new CompositionUndo(textArea);
			textArea.Caret.PositionChanged += OnCaretPositionChanged;
		}

		/// <summary>The caret has left the composed text, for example by a click. The input method should finish.</summary>
		public event EventHandler CaretLeft;

		/// <summary>The part of the document that is being composed, or null.</summary>
		public ISegment Segment {
			get { return segment != null && document == textArea.Document ? segment : null; }
		}

		/// <summary>Shows this text instead of the composed text before it.</summary>
		/// <param name="text">The composed text; an empty one is the end of a dropped composition.</param>
		/// <param name="caret">The place of the caret in it.</param>
		public void Update(string text, int caret)
		{
			if (Segment == null) {
				Reset();
				if (text.Length == 0 || !Begin())
					return;
			}
			isUpdating = true;
			try {
				bool follow = CaretIsInside();
				Replace(text);
				if (follow)
					textArea.Caret.Offset = segment.Offset + Math.Max(0, Math.Min(caret, segment.Length));
			} finally {
				isUpdating = false;
			}
			if (text.Length > 0 && CaretIsInside())
				textArea.Caret.BringCaretToView();
		}

		/// <summary>Types the text that the user has accepted in the place of the composed text.</summary>
		public void Accept(string text)
		{
			if (textArea.Document == null)
				return;
			if (Segment != null && !CaretIsInside()) {
				// The user has clicked elsewhere: the text stays where it was composed, and the caret where it is now.
				isUpdating = true;
				try {
					Replace(text);
				} finally {
					isUpdating = false;
				}
				undo.End();
				Reset();
				return;
			}
			IUndoableOperation removal = removedSelection;
			Drop();
			if (text.Length == 0)
				return;
			textArea.PerformTextInput(text);
			// The replaced selection comes back in the same step.
			UndoStack undoStack = textArea.Document.UndoStack;
			if (removal != null && undoStack.CanEditEntries && undoStack.EntryCount > 1 && undoStack.GetEntry(1) == removal)
				undoStack.TryJoinEntries(2);
		}

		/// <summary>Takes the composed text out again.</summary>
		public void Drop()
		{
			if (Segment != null) {
				isUpdating = true;
				try {
					bool inside = CaretIsInside();
					Replace(string.Empty);
					undo.End();
					if (inside && caretBefore.Line <= document.LineCount && document.GetOffset(caretBefore.Location) == segment.Offset) {
						textArea.Caret.Position = caretBefore;
						if (rectangle != null)
							textArea.Selection = rectangle;
					}
				} finally {
					isUpdating = false;
				}
			}
			Reset();
		}

		bool Begin()
		{
			TextDocument current = textArea.Document;
			if (current == null)
				return false;
			isUpdating = true;
			try {
				if (textArea.Selection.Length > 0) {
					textArea.RemoveSelectedText();
					if (current.UndoStack.CanEditEntries && current.UndoStack.EntryCount > 0)
						removedSelection = current.UndoStack.GetEntry(0);
				}
				if (!textArea.ReadOnlySectionProvider.CanInsert(textArea.Caret.Offset)) {
					removedSelection = null;
					return false;
				}
				rectangle = textArea.Selection as RectangleSelection;
				caretBefore = textArea.Caret.Position;
				textArea.ClearSelection();
			} finally {
				isUpdating = false;
			}
			document = current;
			segment = new AnchorSegment(current, textArea.Caret.Offset, 0);
			return true;
		}

		void Replace(string text)
		{
			int offset = segment.Offset;
			if (segment.Length > 0 || text.Length > 0) {
				document.Replace(offset, segment.Length, text);
				segment = new AnchorSegment(document, offset, text.Length);
			}
			underline.Show(offset, text.Length);
			undo.Update(offset, text.Length);
		}

		bool CaretIsInside()
		{
			int offset = textArea.Caret.Offset;
			return offset >= segment.Offset && offset <= segment.EndOffset;
		}

		void OnCaretPositionChanged(object sender, EventArgs e)
		{
			if (!isUpdating && Segment != null && !CaretIsInside())
				CaretLeft?.Invoke(this, EventArgs.Empty);
		}

		void Reset()
		{
			underline.Show(0, 0);
			undo.End();
			segment = null;
			document = null;
			rectangle = null;
			removedSelection = null;
		}
	}
}
