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
		CoreTextEditContext context;
		static MethodInfo tryGetNativeWindowHandle;
		static bool nativeWindowHandleLookedUp;

		public MacImeSupport(TextArea textArea)
		{
			this.textArea = textArea ?? throw new ArgumentNullException(nameof(textArea));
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
			newContext.SelectionRequested += OnSelectionRequested;
			newContext.TextUpdating += OnTextUpdating;
			if (!newContext.AttachToWindowHandle(handle)) {
				newContext.Dispose();
				return;
			}
			context = newContext;
		}

		/// <summary>
		/// Resolves the native NSWindow*/HWND/X11 handle backing <paramref name="window"/> via
		/// System.Windows.Media.ProGPU.WpfPortableWindowActivation.TryGetNativeWindowHandle, called
		/// through reflection rather than a compile-time reference. The ProGPU.Wpf build currently
		/// pinned by this repo's local nuget feed predates that method (see doc/technotes -
		/// ProGPU.Wpf's package id was renamed mid-flight and the local feed under
		/// librewpf/artifacts/packages/Release/NonShipping hasn't been republished with it yet).
		/// Reflection means this keeps compiling either way: it's a silent no-op (no IME) against
		/// today's pinned build, and starts working with zero code changes once that package is
		/// updated - a hard ProjectReference would either fail to compile today or require
		/// re-publishing that package as part of an unrelated dependency-rename migration.
		/// </summary>
		static bool TryGetNativeWindowHandle(Window window, out IntPtr handle)
		{
			handle = IntPtr.Zero;
			try {
				// Looked up once: this runs on every focus change now.
				if (!nativeWindowHandleLookedUp) {
					Type activationType = AppDomain.CurrentDomain.GetAssemblies()
						.FirstOrDefault(a => a.GetName().Name == "ProGPU.Wpf")
						?.GetType("System.Windows.Media.ProGPU.WpfPortableWindowActivation");
					tryGetNativeWindowHandle = activationType?.GetMethod("TryGetNativeWindowHandle", BindingFlags.Public | BindingFlags.Static);
					// Before ProGPU.Wpf is loaded there is no window to attach to either; look again then.
					nativeWindowHandleLookedUp = activationType != null;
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

		void OnSelectionRequested(object sender, CoreTextSelectionRequestedEventArgs e)
		{
			ISegment segment = textArea.Selection.SurroundingSegment;
			int start = segment != null ? segment.Offset : textArea.Caret.Offset;
			int end = segment != null ? segment.EndOffset : textArea.Caret.Offset;
			e.Request.StartCaretPosition = start;
			e.Request.EndCaretPosition = end;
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

			int newCaretOffset = Math.Max(0, Math.Min(e.NewSelection.EndCaretPosition, textArea.Document.TextLength));
			textArea.Caret.Offset = newCaretOffset;
		}

		public void Dispose() => Release();

		void Release()
		{
			if (context != null) {
				context.SelectionRequested -= OnSelectionRequested;
				context.TextUpdating -= OnTextUpdating;
				context.Dispose();
				context = null;
			}
		}
	}
}
