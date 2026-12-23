// A small editor window that a DevFlow client drives with real Windows input. It only reports what happened;
// drive.py decides whether that is right.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;

using ICSharpCode.AvalonEdit;
using ICSharpCode.AvalonEdit.Editing;
using ICSharpCode.AvalonEdit.Folding;
using ICSharpCode.AvalonEdit.Rendering;

using LeXtudio.DevFlow.Agent.Core;
using LeXtudio.DevFlow.Agent.Wpf;

using Microsoft.Maui.DevFlow.Agent.Core;

namespace WindowsCheck
{
	static class Program
	{
		[STAThread]
		static void Main()
		{
			var app = new Application();
			app.Startup += delegate {
				int port = int.Parse(Environment.GetEnvironmentVariable("DEVFLOW_AGENT_PORT") ?? "9225");
				app.AddWpfDevFlowAgent(new AgentOptions { Port = port });
			};
			app.Run(new CheckWindow());
		}
	}

	/// <summary>Is asked once for every visual line the text view builds, and generates nothing.</summary>
	sealed class LineBuildCounter : VisualLineElementGenerator
	{
		public int Count;

		public override void StartGeneration(ITextRunConstructionContext context)
		{
			base.StartGeneration(context);
			Count++;
		}

		public override int GetFirstInterestedOffset(int startOffset) => -1;

		public override VisualLineElement ConstructElement(int offset) => null;
	}

	/// <summary>
	/// The agent for Microsoft WPF has less than the one for OpenAvalon: it finds only static actions, it doesn't run
	/// them on the UI thread, and it has no press, drag-move and release. So the actions are static, switch to the UI
	/// thread through <see cref="OnUIThread"/> and send the mouse input themselves.
	/// </summary>
	public sealed class CheckWindow : Window
	{
		const int CaretLine = 6;

		static CheckWindow window;
		static readonly TextEditor editor = new TextEditor { FontFamily = new FontFamily("Consolas"), FontSize = 14 };
		static readonly LineBuildCounter builtLines = new LineBuildCounter();
		static FoldingManager foldings;
		static HashSet<object> markersBefore = new HashSet<object>();
		static bool swallowNextButtonUp;
		static int swallowedButtonUps;
		static Window dialog;

		public CheckWindow()
		{
			window = this;
			Title = "AvalonEdit Windows check";
			Left = 40;
			Top = 40;
			Width = 800;
			Height = 600;
			Content = editor;
			editor.TextArea.TextView.ElementGenerators.Add(builtLines);
			// a parent that handles the button's release before the text area sees it
			PreviewMouseLeftButtonUp += (sender, e) => {
				if (swallowNextButtonUp) {
					swallowNextButtonUp = false;
					swallowedButtonUps++;
					e.Handled = true;
				}
			};
		}

		[DevFlowAction("check.reset", Description = "New document with nested open sections, caret inside the innermost one")]
		public static string Reset()
		{
			return OnUIThread(() => {
				if (foldings != null)
					FoldingManager.Uninstall(foldings);
				var text = new StringBuilder("namespace N {\nclass C {\nvoid M() {\n");
				for (int i = 4; i <= 100; i++)
					text.Append("line ").Append(i).Append(" has some words in it\n");
				text.Append("}\n}\n}\n");
				editor.TextArea.MouseSelectionMode = MouseSelectionMode.None;
				editor.Text = text.ToString();
				foldings = FoldingManager.Install(editor.TextArea);
				for (int depth = 0; depth < 3; depth++) {
					foldings.CreateFolding(editor.Document.GetLineByNumber(1 + depth).EndOffset - 1,
						editor.Document.GetLineByNumber(103 - depth).EndOffset);
				}
				// short sections of their own, so that the margin shows more than three markers
				for (int line = 10; line <= 90; line += 5) {
					foldings.CreateFolding(editor.Document.GetLineByNumber(line).EndOffset,
						editor.Document.GetLineByNumber(line + 2).EndOffset);
				}
				editor.ScrollToHome();
				editor.CaretOffset = editor.Document.GetLineByNumber(CaretLine).EndOffset;
				swallowNextButtonUp = false;
				swallowedButtonUps = 0;
				WindowsNativeInput.TryBringToForeground(new WindowInteropHelper(window).Handle);
				window.Activate();
				editor.TextArea.Focus();
				window.UpdateLayout();
				return State();
			});
		}

		[DevFlowAction("check.mark", Description = "Start counting built lines and new folding markers from here")]
		public static string Mark()
		{
			return OnUIThread(() => {
				window.UpdateLayout();
				builtLines.Count = 0;
				markersBefore = new HashSet<object>(Markers());
				return State();
			});
		}

		[DevFlowAction("check.key", Description = "Press and release the key of a letter through the Windows input queue")]
		public static string Key(string letter)
		{
			// The agent's own SendInput calls fail on 64-bit Windows: their INPUT structure is too small.
			byte virtualKey = (byte)char.ToUpperInvariant(letter[0]);
			keybd_event(virtualKey, 0, 0, UIntPtr.Zero);
			keybd_event(virtualKey, 0, KeyUp, UIntPtr.Zero);
			return Sent(true);
		}

		const uint KeyUp = 2;

		[DllImport("user32.dll")]
		static extern void keybd_event(byte virtualKey, byte scanCode, uint flags, UIntPtr extraInfo);

		[DevFlowAction("check.press", Description = "Press the left button at a screen position and hold it")]
		public static string Press(double x, double y)
		{
			return Sent(WindowsNativeInput.TryMousePress((int)Math.Round(x), (int)Math.Round(y), true));
		}

		[DevFlowAction("check.move", Description = "Move the mouse to a screen position; a held button stays down")]
		public static string Move(double x, double y)
		{
			return Sent(WindowsNativeInput.TryMouseDragMove((int)Math.Round(x), (int)Math.Round(y)));
		}

		[DevFlowAction("check.release", Description = "Release the left button at a screen position")]
		public static string Release(double x, double y)
		{
			return Sent(WindowsNativeInput.TryMouseRelease((int)Math.Round(x), (int)Math.Round(y), true));
		}

		static string OnUIThread(Func<string> action) => window.Dispatcher.Invoke(action);

		static string Sent(bool sent) => JsonSerializer.Serialize(new { sent });

		[DevFlowAction("check.scroll-lines", Description = "Scroll down by a number of lines")]
		public static string ScrollLines(int lines)
		{
			return OnUIThread(() => {
				for (int i = 0; i < lines; i++)
					editor.LineDown();
				window.UpdateLayout();
				return State();
			});
		}

		[DevFlowAction("check.swallow-next-button-up", Description = "Let the window handle the next release of the left button")]
		public static string SwallowNextButtonUp()
		{
			return OnUIThread(() => {
				swallowNextButtonUp = true;
				return State();
			});
		}

		[DevFlowAction("check.open-dialog", Description = "Open a modal dialog over the editor")]
		public static string OpenDialog()
		{
			return OnUIThread(() => {
				window.Dispatcher.BeginInvoke(new Action(() => {
					dialog = new Window { Title = "Dialog", Width = 300, Height = 200, Owner = window,
						WindowStartupLocation = WindowStartupLocation.CenterOwner };
					dialog.ShowDialog();
					dialog = null;
				}));
				return State();
			});
		}

		[DevFlowAction("check.close-dialog", Description = "Close the dialog")]
		public static string CloseDialog()
		{
			return OnUIThread(() => {
				dialog?.Close();
				return State();
			});
		}

		[DevFlowAction("check.point", Description = "Screen position of a column in a line")]
		public static string PointOf(int line, int column)
		{
			return OnUIThread(() => {
				TextView view = editor.TextArea.TextView;
				view.EnsureVisualLines();
				Point p = view.GetVisualPosition(new TextViewPosition(line, column), VisualYPosition.LineMiddle) - view.ScrollOffset;
				Point screen = view.PointToScreen(p);
				return JsonSerializer.Serialize(new { x = screen.X, y = screen.Y });
			});
		}

		[DevFlowAction("check.marker-point", Description = "Screen position of the folding marker with this index")]
		public static string MarkerPoint(int index)
		{
			return OnUIThread(() => {
				UIElement marker = Markers()[index];
				Point screen = marker.PointToScreen(new Point(marker.RenderSize.Width / 2, marker.RenderSize.Height / 2));
				return JsonSerializer.Serialize(new { x = screen.X, y = screen.Y });
			});
		}

		[DevFlowAction("check.state", Description = "What the editor shows now")]
		public static string State()
		{
			return OnUIThread(() => {
				List<UIElement> markers = Markers();
				TextView view = editor.TextArea.TextView;
				return JsonSerializer.Serialize(new Dictionary<string, object> {
					["foreground"] = WindowsNativeInput.IsForegroundWindow(new WindowInteropHelper(window).Handle),
					["focused"] = editor.TextArea.IsKeyboardFocusWithin,
					["textLength"] = editor.Document.TextLength,
					["caretLine"] = editor.TextArea.Caret.Line,
					["visibleLines"] = view.VisualLinesValid ? view.VisualLines.Count : -1,
					["builtLines"] = builtLines.Count,
					["markers"] = markers.Count,
					["newMarkers"] = markers.Count(m => !markersBefore.Contains(m)),
					["foldedSections"] = foldings == null ? 0 : foldings.AllFoldings.Count(f => f.IsFolded),
					["mode"] = editor.TextArea.MouseSelectionMode.ToString(),
					["leftButton"] = Mouse.LeftButton.ToString(),
					["captured"] = Mouse.Captured != null,
					["selectionStart"] = editor.SelectionStart,
					["selectionLength"] = editor.SelectionLength,
					["swallowedButtonUps"] = swallowedButtonUps,
					["dialogOpen"] = dialog != null && dialog.IsVisible,
				});
			});
		}

		static List<UIElement> Markers()
		{
			var result = new List<UIElement>();
			FoldingMargin margin = editor.TextArea.LeftMargins.OfType<FoldingMargin>().FirstOrDefault();
			if (margin != null) {
				for (int i = 0; i < VisualTreeHelper.GetChildrenCount(margin); i++)
					result.Add((UIElement)VisualTreeHelper.GetChild(margin, i));
			}
			return result;
		}
	}
}
