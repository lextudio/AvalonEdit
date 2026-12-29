// Cross-platform (non-Windows) IME support for AvalonEdit, backed by TextCore.Uno's
// CoreTextEditContext/MacOSTextInputAdapter (the original NSTextInputClient bridge -
// see doc comments on LeXtudio.UI.Text.Core.MacOSTextInputAdapter). ImeSupport.cs still owns the
// Windows imm32 path unchanged; this class is only ever constructed/used when
// !OperatingSystem.IsWindows().

using System;
using System.Linq;
using System.Reflection;
using System.Windows;
using System.Windows.Input;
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
		bool caretLeftComposition;
		bool isUpdatingText;
		bool tookInputMethodFromWpf;
		// The window that has lent the context, on X11.
		Window lender;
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
			Window window = GetWindow();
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

			// Coordinates in a Wayland surface are logical at every scale.
			double dpiScale = tookInputMethodFromWpf ? 1 : VisualTreeHelper.GetDpi(textArea).DpiScaleX;
			if (lender != null) {
				// The context of OpenAvalon takes logical units and scales them itself.
				context.NotifyCaretRectChanged(windowRect.X, windowRect.Y, windowRect.Width, windowRect.Height, dpiScale);
				return;
			}
			context.NotifyCaretRectChanged(
				windowRect.X * dpiScale, windowRect.Y * dpiScale,
				windowRect.Width * dpiScale, windowRect.Height * dpiScale, dpiScale);
		}

		// Window.GetWindow follows the logical parents, and in a floating window of a docking layout they lead to the main
		// window, whose surface never gets the input meant for the floating one.
		Window GetWindow()
		{
			if (lender != null)
				return lender;
			Window window = Window.GetWindow(textArea);
			// Only for Wayland and a lent context; macOS keeps the window it always had.
			if (PresentationSource.FromVisual(textArea)?.RootVisual is Window root && root != window
			    && WaylandWindow.TryGetSurface(root, out _, out _))
				return root;
			return window;
		}

		void Attach()
		{
			if (context != null)
				return;

			Window window = GetWindow();
			if (window == null)
				return;
			// A native Wayland window has a surface instead of a handle.
			bool isWayland = WaylandWindow.TryGetSurface(window, out IntPtr display, out IntPtr surface);
			if (!isWayland && TryBorrow(PresentationSource.FromVisual(textArea)?.RootVisual as Window ?? window))
				return;
			IntPtr handle = IntPtr.Zero;
			if (!isWayland && (!TryGetNativeWindowHandle(window, out handle) || handle == IntPtr.Zero))
				return;

			var newContext = CoreTextServicesManager.GetForCurrentView().CreateEditContext();
			Connect(newContext);
			if (!(isWayland ? newContext.AttachToWaylandSurface(display, surface) : newContext.AttachToWindowHandle(handle))) {
				newContext.Dispose();
				return;
			}
			if (isWayland) {
				// WPF's own input method would type the same text again, and it does not know the caret of this editor. It
				// lets go before this context takes the focus: the compositor has one state for the whole program, so a
				// later "disable" would turn this one off.
				InputMethod.SetIsInputMethodEnabled(textArea, false);
				tookInputMethodFromWpf = true;
				WaylandWindow.UpdateInputMethodsOfWpf();
			}
			context = newContext;
			FollowSelection();
		}

		void FollowSelection()
		{
			textArea.Caret.PositionChanged += OnSelectionChanged;
			textArea.SelectionChanged += OnSelectionChanged;
			// The Linux adapters do not ask where the caret is: without this they would type at the start of the document.
			OnSelectionChanged(null, EventArgs.Empty);
		}

		// On X11 the window passes its keys to the input method through its own context only. A context attached here gets
		// none, and OpenAvalon, which cannot know the caret of this editor, showed the composed text in its top left corner.
		bool TryBorrow(Window window)
		{
			CoreTextEditContext lent = LentTextEditContext.Borrow(window, this, OnLoanEnded);
			if (lent == null)
				return false;
			Connect(lent);
			context = lent;
			lender = window;
			FollowSelection();
			return true;
		}

		// The context belongs to the window: it is neither told to let go nor disposed here.
		void OnLoanEnded()
		{
			if (lender == null)
				return;
			lender = null;
			Disconnect();
			context = null;
			OnCompositionCompleted(null, null);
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
			if (lender != null && composing && !isUpdatingText) {
				// IBus would go on where the composition began. The next loan is a new context, which knows nothing of it.
				Release();
				OnGotKeyboardFocus();
				return;
			}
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
			if (caretLeftComposition) {
				caretLeftComposition = false;
				// The adapter goes on behind the text it has put in, unless it is told where the caret is.
				if (context != null)
					OnSelectionChanged(null, EventArgs.Empty);
			}
		}

		void OnTextUpdating(object sender, CoreTextTextUpdatingEventArgs e)
		{
			isUpdatingText = true;
			try {
				UpdateText(e);
			} finally {
				isUpdatingText = false;
			}
		}

		void UpdateText(CoreTextTextUpdatingEventArgs e)
		{
			int start = Math.Min(e.Range.StartCaretPosition, e.Range.EndCaretPosition);
			int end = Math.Max(e.Range.StartCaretPosition, e.Range.EndCaretPosition);
			start = Math.Max(0, Math.Min(start, textArea.Document.TextLength));
			end = Math.Max(start, Math.Min(end, textArea.Document.TextLength));

			if (!textArea.ReadOnlySectionProvider.CanInsert(start))
				return;

			// On Wayland a click ends the composition, but the text comes only after the click has moved the caret. The caret
			// then stays there: taken back in the middle of the click, it would begin a selection up to the pointer.
			ISegment composed = composing ? underline.Segment : null;
			caretLeftComposition = composed != null && (textArea.Caret.Offset < composed.Offset || textArea.Caret.Offset > composed.EndOffset);

			// Undo has taken the composed text out of the document: the input method still wants to replace it, and would
			// replace the text behind it.
			if (composed != null && composed.Length == 0)
				start = end = composed.Offset;

			textArea.Document.Replace(start, end - start, e.NewText);
			// A selection that was replaced grows around the new text, and the next key would replace that.
			if (!caretLeftComposition)
				textArea.ClearSelection();
			if (composing) {
				underline.Show(start, e.NewText.Length);
				undo.Update(start, e.NewText.Length);
			}

			if (caretLeftComposition)
				return;
			int newCaretOffset = Math.Max(0, Math.Min(e.NewSelection.EndCaretPosition, textArea.Document.TextLength));
			textArea.Caret.Offset = newCaretOffset;
		}

		void Disconnect()
		{
			textArea.Caret.PositionChanged -= OnSelectionChanged;
			textArea.SelectionChanged -= OnSelectionChanged;
			context.SelectionRequested -= OnSelectionRequested;
			context.TextUpdating -= OnTextUpdating;
			context.CompositionStarted -= OnCompositionStarted;
			context.CompositionCompleted -= OnCompositionCompleted;
		}

		public void Dispose() => Release();

		void Release()
		{
			if (lender != null) {
				LentTextEditContext.Return(lender, this);
				// A window that is closed already does not answer.
				OnLoanEnded();
				return;
			}
			if (context != null) {
				// The compositor has one state for the whole program, and disposing alone leaves it on: the input method
				// would take the keys of the next element, which may be one that cannot compose, and lose them.
				if (tookInputMethodFromWpf)
					context.NotifyFocusLeave();
				Disconnect();
				context.Dispose();
				context = null;
				if (tookInputMethodFromWpf) {
					tookInputMethodFromWpf = false;
					textArea.ClearValue(InputMethod.IsInputMethodEnabledProperty);
				}
				OnCompositionCompleted(null, null);
			}
		}
	}
}
