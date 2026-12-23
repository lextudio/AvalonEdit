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

using ICSharpCode.AvalonEdit.Document;

namespace ICSharpCode.AvalonEdit.Editing
{
	/// <summary>
	/// Makes one undo step of everything that an input method changes from the start of a composition to its end, and none of
	/// a composition that it drops.
	/// </summary>
	/// <remarks>
	/// Every change has reached the document and the undo stack as usual; this joins its entry with those before it. So the
	/// undo stack is complete at any time, also when the user undoes, saves or changes the document during a composition. An
	/// entry that is not a change of the composed text is never joined.
	/// </remarks>
	sealed class CompositionUndo
	{
		readonly TextArea textArea;
		TextDocument document;
		UndoStack undoStack;
		// The composition's entry, as long as it is known and nothing else came after it.
		IUndoableOperation entry;
		// The composed text now, and what was in its place before the entry.
		int start;
		string text;
		string textBefore;

		public CompositionUndo(TextArea textArea)
		{
			this.textArea = textArea;
		}

		/// <summary>The input method has changed the composed text, which is this part of the document now.</summary>
		public void Update(int offset, int length)
		{
			TextDocument current = textArea.Document;
			if (current != document || current?.UndoStack != undoStack)
				entry = null;
			document = current;
			undoStack = current?.UndoStack;
			if (current == null || !undoStack.CanEditEntries || offset < 0 || offset + length > current.TextLength) {
				entry = null;
				return;
			}

			string newText = current.GetText(offset, length);
			if (entry == null || offset != start || !Continue(newText))
				Begin(offset, newText);
			text = newText;
		}

		/// <summary>The composition is over.</summary>
		public void End()
		{
			if (entry != null && document == textArea.Document && undoStack == document.UndoStack && undoStack.CanEditEntries) {
				// A host deletes the text of a dropped composition before it says that there is none.
				if (undoStack.EntryCount > 0 && undoStack.GetEntry(0) != entry)
					Update(start, 0);
				if (entry != null && undoStack.EntryCount > 0 && undoStack.GetEntry(0) == entry && text == textBefore)
					undoStack.DropEntry();
			}
			entry = null;
			document = null;
			undoStack = null;
			text = textBefore = null;
		}

		// Joins the entries since the composition's own one with it. False if they are not all changes of the composed text.
		bool Continue(string newText)
		{
			string before = newText;
			int count = 0;
			while (true) {
				if (count == undoStack.EntryCount)
					return false;
				IUndoableOperation next = undoStack.GetEntry(count);
				if (next == entry)
					break;
				bool isFirst = false;
				if (!Revert(next, start, ref before, ref isFirst))
					return false;
				count++;
			}
			if (before != text)
				return false;
			if (!undoStack.TryJoinEntries(count + 1)) {
				// The document was saved during the composition: one step back to that state, and one to the state before.
				if (count == 0 || !undoStack.TryJoinEntries(count))
					return false;
				textBefore = text;
			}
			entry = undoStack.GetEntry(0);
			return true;
		}

		// The first change of a composition: a host types it character by character. Something else may also have come between.
		void Begin(int offset, string newText)
		{
			entry = null;
			start = offset;
			string before = newText;
			int count = 0;
			bool isFirst = newText.Length == 0;
			while (!isFirst && count < undoStack.EntryCount && Revert(undoStack.GetEntry(count), offset, ref before, ref isFirst))
				count++;
			if (count > 0 && undoStack.TryJoinEntries(count)) {
				entry = undoStack.GetEntry(0);
				textBefore = before;
			}
		}

		/// <summary>
		/// Finds the composed text before an operation, if that changed nothing but the composed text and the caret.
		/// </summary>
		/// <param name="operation">The operation.</param>
		/// <param name="offset">Where the composed text starts.</param>
		/// <param name="composed">The composed text after the operation, and on success before it.</param>
		/// <param name="isFirst">Set if the composed text begins with this operation: it wrote all of it.</param>
		bool Revert(IUndoableOperation operation, int offset, ref string composed, ref bool isFirst)
		{
			if (operation is TextArea.RestoreCaretAndSelectionUndoAction)
				return true;
			string result = composed;
			if (operation is UndoOperationGroup group) {
				foreach (IUndoableOperation part in group.Operations) {
					if (!Revert(part, offset, ref result, ref isFirst))
						return false;
				}
			} else if (operation is DocumentChangeOperation changeOperation && changeOperation.Document == document) {
				DocumentChangeEventArgs change = changeOperation.Change;
				int position = change.Offset - offset;
				string inserted = change.InsertedText.Text;
				if (position < 0 || position + inserted.Length > result.Length
					|| string.CompareOrdinal(result, position, inserted, 0, inserted.Length) != 0)
					return false;
				if (inserted.Length > 0 && inserted.Length == result.Length)
					isFirst = true;
				result = result.Substring(0, position) + change.RemovedText.Text + result.Substring(position + inserted.Length);
			} else {
				return false;
			}
			composed = result;
			return true;
		}
	}
}
