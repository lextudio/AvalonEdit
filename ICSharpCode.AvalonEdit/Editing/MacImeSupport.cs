// Cross-platform (non-Windows) IME support for AvalonEdit, backed by TextCore.Uno's
// CoreTextEditContext/MacOSTextInputAdapter (the original NSTextInputClient bridge -
// see doc comments on LeXtudio.UI.Text.Core.MacOSTextInputAdapter). ImeSupport.cs still owns the
// Windows imm32 path unchanged; this class is only ever constructed/used when
// !OperatingSystem.IsWindows().

using System;
using System.Linq;
using System.Reflection;
using System.Windows;
using System.Windows.Media;

using ICSharpCode.AvalonEdit.Document;
using LeXtudio.UI.Text.Core;

namespace ICSharpCode.AvalonEdit.Editing
{
	sealed class MacImeSupport : IDisposable
	{
		readonly TextArea textArea;
		readonly CompositionUnderline underline;
		readonly CompositionUndo undo;
		CoreTextEditContext context;
		bool composing;
		static MethodInfo tryGetNativeWindowHandle;
		static bool nativeWindowHandleLookedUp;

		public MacImeSupport(TextArea textArea)
		{
			this.textArea = textArea ?? throw new ArgumentNullException(nameof(textArea));
			underline = new CompositionUnderline(textArea);
			undo = new CompositionUndo(textArea);
			// A text area taken out of the window does not always lose the keyboard focus first.
			textArea.Unloaded += delegate { Release(); };
			// A docking layout can move a focused text area to another parent: it is unloaded and loaded again without
			// a focus change in between.
			textArea.Loaded += delegate {
				if (this.textArea.IsKeyboardFocused)
					OnGotKeyboardFocus();
			};
		}

		// The context lives only while the text area has the keyboard focus. The platform adapter registers one
		// context per native window (the last one attached), statically: a context kept for the life of the text area
		// kept the text area, its editor and its document alive after the editor was closed, and with two editors in
		// one window the one created first lost its input method to the one created later.
		public void OnGotKeyboardFocus()
		{
			Attach();
			if (context != null) {
				context.NotifyFocusEnter();
				UpdateCompositionWindow();
			}
		}

		public void OnLostKeyboardFocus()
		{
			// Disposing ends a composition in progress, as leaving the focus does.
			Release();
		}

		public void UpdateCompositionWindow()
		{
			if (context == null)
				return;
			Window window = Window.GetWindow(textArea);
			if (window == null)
				return;

			Rect caretRect = textArea.Caret.CalculateCaretRectangle();
			if (caretRect.IsEmpty)
				return;
			caretRect.Offset(-textArea.TextView.ScrollOffset.X, -textArea.TextView.ScrollOffset.Y);

			GeneralTransform transform;
			try {
				transform = textArea.TextView.TransformToAncestor(window);
			} catch (InvalidOperationException) {
				// Visual tree disconnected during file-switch — safe to ignore.
				return;
			}
			Rect windowRect = transform.TransformBounds(caretRect);

			double dpiScale = VisualTreeHelper.GetDpi(textArea).DpiScaleX;
			context.NotifyCaretRectChanged(
				windowRect.X * dpiScale, windowRect.Y * dpiScale,
				windowRect.Width * dpiScale, windowRect.Height * dpiScale, dpiScale);
		}

		void Attach()
		{
			if (context != null)
				return;

			Window window = Window.GetWindow(textArea);
			if (window == null)
				return;
			if (!TryGetNativeWindowHandle(window, out IntPtr handle) || handle == IntPtr.Zero)
				return;

			var newContext = CoreTextServicesManager.GetForCurrentView().CreateEditContext();
			Connect(newContext);
			if (!newContext.AttachToWindowHandle(handle)) {
				newContext.Dispose();
				return;
			}
			context = newContext;
			textArea.Caret.PositionChanged += OnSelectionChanged;
			textArea.SelectionChanged += OnSelectionChanged;
		}

		/// <summary>Lets the input method edit through this context.</summary>
		internal void Connect(CoreTextEditContext newContext)
		{
			newContext.SelectionRequested += OnSelectionRequested;
			newContext.TextUpdating += OnTextUpdating;
			newContext.CompositionStarted += OnCompositionStarted;
			newContext.CompositionCompleted += OnCompositionCompleted;
		}

		/// <summary>The text being composed, which is underlined, or null.</summary>
		internal ISegment ComposedText {
			get { return underline.Segment; }
		}

		// A caret that moves away from a composition ends it. Otherwise the text composed so far stays where it is and
		// the chosen candidate goes to the new place. The context ignores the moves its own edits cause.
		void OnSelectionChanged(object sender, EventArgs e)
		{
			GetSelection(out int start, out int end);
			context.NotifySelectionChanged(new CoreTextRange { StartCaretPosition = start, EndCaretPosition = end });
		}

		/// <summary>
		/// Resolves the native NSWindow*/HWND/X11 handle backing <paramref name="window"/> via
		/// System.Windows.Media.ProGPU.WpfPortableWindowActivation.TryGetNativeWindowHandle, called
		/// through reflection rather than a compile-time reference, so the editor needs no reference to
		/// OpenAvalon's platform layer. The type lives in the OpenAvalon.Wpf assembly; without it there is
		/// no IME attachment.
		/// </summary>
		static bool TryGetNativeWindowHandle(Window window, out IntPtr handle)
		{
			handle = IntPtr.Zero;
			try {
				// Looked up once: this runs on every focus change now.
				if (!nativeWindowHandleLookedUp) {
					tryGetNativeWindowHandle = FindNativeWindowHandleMethod(out bool loaded);
					// Before OpenAvalon.Wpf is loaded there is no window to attach to either; look again then.
					nativeWindowHandleLookedUp = loaded;
				}
				MethodInfo method = tryGetNativeWindowHandle;
				if (method == null)
					return false;

				object[] args = { window, IntPtr.Zero };
				bool ok = (bool)method.Invoke(null, args);
				if (ok)
					handle = (IntPtr)args[1];
				return ok;
			} catch (Exception) {
				return false;
			}
		}

		/// <summary>
		/// OpenAvalon's method, or null; <paramref name="loaded"/> is false while its assembly is not loaded yet.
		/// </summary>
		internal static MethodInfo FindNativeWindowHandleMethod(out bool loaded)
		{
			Type activationType = AppDomain.CurrentDomain.GetAssemblies()
				.FirstOrDefault(a => a.GetName().Name == "OpenAvalon.Wpf")
				?.GetType("System.Windows.Media.ProGPU.WpfPortableWindowActivation");
			loaded = activationType != null;
			return activationType?.GetMethod("TryGetNativeWindowHandle", BindingFlags.Public | BindingFlags.Static);
		}

		void OnSelectionRequested(object sender, CoreTextSelectionRequestedEventArgs e)
		{
			GetSelection(out int start, out int end);
			e.Request.StartCaretPosition = start;
			e.Request.EndCaretPosition = end;
		}

		void GetSelection(out int start, out int end)
		{
			ISegment segment = textArea.Selection.SurroundingSegment;
			start = segment != null ? segment.Offset : textArea.Caret.Offset;
			end = segment != null ? segment.EndOffset : textArea.Caret.Offset;
		}

		void OnCompositionStarted(object sender, CoreTextCompositionStartedEventArgs e)
		{
			composing = true;
		}

		void OnCompositionCompleted(object sender, CoreTextCompositionCompletedEventArgs e)
		{
			composing = false;
			underline.Show(0, 0);
			undo.End();
		}

		void OnTextUpdating(object sender, CoreTextTextUpdatingEventArgs e)
		{
			int start = Math.Min(e.Range.StartCaretPosition, e.Range.EndCaretPosition);
			int end = Math.Max(e.Range.StartCaretPosition, e.Range.EndCaretPosition);
			start = Math.Max(0, Math.Min(start, textArea.Document.TextLength));
			end = Math.Max(start, Math.Min(end, textArea.Document.TextLength));

			if (!textArea.ReadOnlySectionProvider.CanInsert(start))
				return;

			textArea.Document.Replace(start, end - start, e.NewText);
			if (composing) {
				underline.Show(start, e.NewText.Length);
				undo.Update(start, e.NewText.Length);
			}

			int newCaretOffset = Math.Max(0, Math.Min(e.NewSelection.EndCaretPosition, textArea.Document.TextLength));
			textArea.Caret.Offset = newCaretOffset;
		}

		public void Dispose() => Release();

		void Release()
		{
			if (context != null) {
				textArea.Caret.PositionChanged -= OnSelectionChanged;
				textArea.SelectionChanged -= OnSelectionChanged;
				context.SelectionRequested -= OnSelectionRequested;
				context.TextUpdating -= OnTextUpdating;
				context.CompositionStarted -= OnCompositionStarted;
				context.CompositionCompleted -= OnCompositionCompleted;
				context.Dispose();
				context = null;
				OnCompositionCompleted(null, null);
			}
		}
	}
}
