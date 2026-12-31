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
using System.ComponentModel;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;

namespace ICSharpCode.AvalonEdit.Editing
{
	class ImeSupport
	{
		readonly TextArea textArea;
		IntPtr currentContext;
		IntPtr previousContext;
		IntPtr defaultImeWnd;
		HwndSource hwndSource;
		EventHandler requerySuggestedHandler; // we need to keep the event handler instance alive because CommandManager.RequerySuggested uses weak references
		bool isReadOnly;
		readonly MacImeSupport macImeSupport;
		readonly InlineComposition composition;

		public ImeSupport(TextArea textArea)
		{
			if (textArea == null)
				throw new ArgumentNullException("textArea");
			this.textArea = textArea;
			if (!OperatingSystem.IsWindows())
				macImeSupport = new MacImeSupport(textArea);
			else {
				composition = new InlineComposition(textArea);
				composition.CaretLeft += OnCaretLeftComposition;
			}
			InputMethod.SetIsInputMethodSuspended(this.textArea, textArea.Options.EnableImeSupport);
			// We listen to CommandManager.RequerySuggested for both caret offset changes and changes to the set of read-only sections.
			// This is because there's no dedicated event for read-only section changes; but RequerySuggested needs to be raised anyways
			// to invalidate the Paste command.
			requerySuggestedHandler = OnRequerySuggested;
			CommandManager.RequerySuggested += requerySuggestedHandler;
			textArea.OptionChanged += TextAreaOptionChanged;
		}

		void OnRequerySuggested(object sender, EventArgs e)
		{
			UpdateImeEnabled();
		}

		void TextAreaOptionChanged(object sender, PropertyChangedEventArgs e)
		{
			if (e.PropertyName == "EnableImeSupport") {
				InputMethod.SetIsInputMethodSuspended(this.textArea, textArea.Options.EnableImeSupport);
				UpdateImeEnabled();
			}
		}

		public void OnGotKeyboardFocus(KeyboardFocusChangedEventArgs e)
		{
			if (macImeSupport != null) {
				macImeSupport.OnGotKeyboardFocus();
				return;
			}
			UpdateImeEnabled();
		}

		public void OnLostKeyboardFocus(KeyboardFocusChangedEventArgs e)
		{
			if (macImeSupport != null) {
				macImeSupport.OnLostKeyboardFocus();
				return;
			}
			if (e.OldFocus == textArea && currentContext != IntPtr.Zero)
				ImeNativeWrapper.NotifyIme(currentContext);
			ClearContext();
		}

		void UpdateImeEnabled()
		{
			if (macImeSupport != null) {
				// ImeNativeWrapper P/Invokes imm32.dll/msctf.dll, which don't exist outside
				// Windows - the real cross-platform composition path is MacImeSupport
				// (TextCore.Uno's CoreTextEditContext/MacOSTextInputAdapter), driven from
				// OnGotKeyboardFocus/OnLostKeyboardFocus/UpdateCompositionWindow instead.
				return;
			}
			if (textArea.Options.EnableImeSupport && textArea.IsKeyboardFocused) {
				bool newReadOnly = !textArea.ReadOnlySectionProvider.CanInsert(textArea.Caret.Offset);
				if (hwndSource == null || isReadOnly != newReadOnly) {
					ClearContext(); // clear existing context (on read-only change)
					isReadOnly = newReadOnly;
					CreateContext();
				}
			} else {
				ClearContext();
			}
		}

		// The message of the input method changes the document, so it must not come while the caret is moving.
		void OnCaretLeftComposition(object sender, EventArgs e)
		{
			textArea.Dispatcher.BeginInvoke(new Action(delegate {
				if (composition.Segment != null && currentContext != IntPtr.Zero)
					ImeNativeWrapper.CompleteComposition(currentContext);
			}));
		}

		void ClearContext()
		{
			composition.Drop();
			if (hwndSource != null) {
				ImeNativeWrapper.ImmAssociateContext(hwndSource.Handle, previousContext);
				ImeNativeWrapper.ImmReleaseContext(defaultImeWnd, currentContext);
				currentContext = IntPtr.Zero;
				defaultImeWnd = IntPtr.Zero;
				hwndSource.RemoveHook(WndProc);
				hwndSource = null;
			}
		}

		void CreateContext()
		{
			hwndSource = (HwndSource)PresentationSource.FromVisual(this.textArea);
			if (hwndSource != null) {
				if (isReadOnly) {
					defaultImeWnd = IntPtr.Zero;
					currentContext = IntPtr.Zero;
				} else {
					defaultImeWnd = ImeNativeWrapper.ImmGetDefaultIMEWnd(IntPtr.Zero);
					currentContext = ImeNativeWrapper.ImmGetContext(defaultImeWnd);
				}
				// Before the context: associating it sends WM_IME_SETCONTEXT.
				hwndSource.AddHook(WndProc);
				previousContext = ImeNativeWrapper.ImmAssociateContext(hwndSource.Handle, currentContext);
				// UpdateCompositionWindow() will be called by the caret becoming visible

				var threadMgr = ImeNativeWrapper.GetTextFrameworkThreadManager();
				if (threadMgr != null) {
					// Even though the docs says passing null is invalid, this seems to help
					// activating the IME on the default input context that is shared with WPF
					threadMgr.SetFocus(IntPtr.Zero);
				}
			}
		}

		IntPtr WndProc(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
		{
			switch (msg) {
				case ImeNativeWrapper.WM_INPUTLANGCHANGE:
					// Don't mark the message as handled; other windows
					// might want to handle it as well.

					// If we have a context, recreate it
					if (hwndSource != null) {
						ClearContext();
						CreateContext();
					}
					break;
				// The composed text is shown in the document. Windows opens its own composition window for a message that
				// reaches the default window procedure.
				case ImeNativeWrapper.WM_IME_SETCONTEXT:
					handled = true;
					return ImeNativeWrapper.SetContextWithoutCompositionWindow(hWnd, wParam, lParam);
				case ImeNativeWrapper.WM_IME_STARTCOMPOSITION:
					handled = true;
					UpdateCompositionWindow();
					break;
				case ImeNativeWrapper.WM_IME_COMPOSITION:
					handled = true;
					OnComposition(unchecked((int)lParam.ToInt64()));
					break;
				case ImeNativeWrapper.WM_IME_ENDCOMPOSITION:
					handled = true;
					composition.Drop();
					break;
			}
			return IntPtr.Zero;
		}

		void OnComposition(int changes)
		{
			if (currentContext == IntPtr.Zero)
				return;
			// One message can bring accepted text and the start of the next composition.
			if ((changes & ImeNativeWrapper.GCS_RESULTSTR) != 0)
				composition.Accept(ImeNativeWrapper.GetCompositionString(currentContext, ImeNativeWrapper.GCS_RESULTSTR));
			if ((changes & ImeNativeWrapper.GCS_COMPSTR) != 0 || changes == 0) {
				string text = changes == 0 ? string.Empty : ImeNativeWrapper.GetCompositionString(currentContext, ImeNativeWrapper.GCS_COMPSTR);
				composition.Update(text, ImeNativeWrapper.GetCompositionCaret(currentContext));
			} else if ((changes & ImeNativeWrapper.GCS_CURSORPOS) != 0 && composition.Segment is { } segment) {
				composition.Update(textArea.Document.GetText(segment), ImeNativeWrapper.GetCompositionCaret(currentContext));
			}
			// The place of the caret is unknown until the changed line is laid out.
			textArea.TextView.EnsureVisualLines();
			UpdateCompositionWindow();
		}

		public void UpdateCompositionWindow()
		{
			if (macImeSupport != null) {
				macImeSupport.UpdateCompositionWindow();
				return;
			}
			if (currentContext != IntPtr.Zero) {
				ImeNativeWrapper.SetCompositionFont(hwndSource, currentContext, textArea);
				// The list of candidates stands below the start of the composed text.
				TextViewPosition position = textArea.Caret.Position;
				if (composition.Segment is { } segment && textArea.Caret.Offset >= segment.Offset && textArea.Caret.Offset <= segment.EndOffset)
					position = new TextViewPosition(textArea.Document.GetLocation(segment.Offset),
						Math.Max(0, position.VisualColumn - (textArea.Caret.Offset - segment.Offset)));
				ImeNativeWrapper.SetCompositionWindow(hwndSource, currentContext, textArea, position);
			}
		}
	}
}
