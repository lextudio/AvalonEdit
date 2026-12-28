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
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Windows;

namespace ICSharpCode.AvalonEdit.Editing
{
	/// <summary>
	/// The <c>wl_surface</c> of an OpenAvalon window on native Wayland, for the input method. OpenAvalon has no public
	/// member for it, so it is found by reflection; without it WPF's own input method goes on working for the editor.
	/// </summary>
	static class WaylandWindow
	{
		static MethodInfo tryGetActiveHost;
		static PropertyInfo silkWindow;
		static MethodInfo updateAll;
		static bool lookedUp;

		/// <summary>True when all members were found; false also while OpenAvalon's assembly is not loaded yet.</summary>
		internal static bool IsFound {
			get {
				if (!lookedUp)
					LookUp();
				return tryGetActiveHost != null && silkWindow != null && updateAll != null;
			}
		}

		static void LookUp()
		{
			Assembly assembly = Array.Find(AppDomain.CurrentDomain.GetAssemblies(), a => a.GetName().Name == "OpenAvalon.Wpf");
			if (assembly == null)
				return;
			lookedUp = true;
			const BindingFlags anyStatic = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static;
			tryGetActiveHost = assembly.GetType("System.Windows.Media.ProGPU.WpfPortableWindowActivation")?.GetMethod("TryGetActiveHost", anyStatic);
			silkWindow = tryGetActiveHost?.GetParameters()[1].ParameterType.GetElementType()?.GetProperty("SilkWindow");
			updateAll = Type.GetType("System.Windows.Media.ProGPU.Platform.TextCoreTextInput, OpenAvalon.Desktop", false)?.GetMethod("UpdateAll", anyStatic, null, Type.EmptyTypes, null);
		}

		/// <summary>The <c>wl_display*</c> and <c>wl_surface*</c> of a window; false for every other kind of window.</summary>
		internal static bool TryGetSurface(Window window, out IntPtr display, out IntPtr surface)
		{
			display = surface = IntPtr.Zero;
			if (!OperatingSystem.IsLinux())
				return false;
			try {
				if (!IsFound)
					return false;
				object[] args = { window, null };
				if (!(bool)tryGetActiveHost.Invoke(null, args) || args[1] == null)
					return false;
				// IWindow.Native.Wayland of Silk.NET: (nint Display, nint Surface)?
				PropertyInfo nativeProperty = Property(silkWindow.PropertyType, "Native");
				object native = nativeProperty?.GetValue(silkWindow.GetValue(args[1]));
				if (native == null || Property(nativeProperty.PropertyType, "Wayland")?.GetValue(native) is not ITuple { Length: 2 } wayland)
					return false;
				display = (IntPtr)wayland[0];
				surface = (IntPtr)wayland[1];
				return display != IntPtr.Zero && surface != IntPtr.Zero;
			} catch (Exception) {
				return false;
			}
		}

		/// <summary>Has WPF's own input methods look at the keyboard focus now instead of at the next turn of the loop.</summary>
		internal static void UpdateInputMethodsOfWpf()
		{
			try {
				updateAll?.Invoke(null, null);
			} catch (TargetInvocationException) {
				// It looks again by itself.
			}
		}

		// GetProperty does not search the interfaces an interface inherits from.
		static PropertyInfo Property(Type type, string name)
		{
			PropertyInfo property = type.GetProperty(name);
			foreach (Type parent in type.GetInterfaces())
				property ??= parent.GetProperty(name);
			return property;
		}

		/// <summary>True when the window type has the property that holds the Wayland surface.</summary>
		internal static bool HasSurfaceProperty {
			get {
				PropertyInfo native = IsFound ? Property(silkWindow.PropertyType, "Native") : null;
				return native != null && Property(native.PropertyType, "Wayland") != null;
			}
		}
	}
}
