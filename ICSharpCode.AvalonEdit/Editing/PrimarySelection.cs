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

namespace ICSharpCode.AvalonEdit.Editing
{
	/// <summary>
	/// The primary selection of X11 and Wayland (selected text, pasted with a middle click), as OpenAvalon
	/// offers it through <c>ProGPU.Wpf.Interop.PortablePrimarySelection</c>. Found by reflection, so the
	/// editor needs no reference to OpenAvalon's platform layer; on Windows WPF, macOS and phones it is absent
	/// or unavailable and nothing changes.
	/// </summary>
	static class PrimarySelection
	{
		static readonly Func<bool> isAvailable;
		static readonly Func<string> getText;
		static readonly Action<string> setText;

		static PrimarySelection()
		{
			try {
				Type type = Type.GetType("ProGPU.Wpf.Interop.PortablePrimarySelection, OpenAvalon.Abstractions", false);
				if (type == null)
					return;
				MethodInfo available = type.GetProperty("IsAvailable", BindingFlags.Public | BindingFlags.Static)?.GetGetMethod();
				MethodInfo get = type.GetMethod("GetText", BindingFlags.Public | BindingFlags.Static, null, Type.EmptyTypes, null);
				MethodInfo set = type.GetMethod("SetText", BindingFlags.Public | BindingFlags.Static, null, new[] { typeof(string) }, null);
				if (available == null || get == null || set == null)
					return;
				isAvailable = (Func<bool>)available.CreateDelegate(typeof(Func<bool>));
				getText = (Func<string>)get.CreateDelegate(typeof(Func<string>));
				setText = (Action<string>)set.CreateDelegate(typeof(Action<string>));
			} catch (Exception) {
				isAvailable = null;
			}
		}

		/// <summary>True when OpenAvalon's interop type was found, whether or not this platform has a primary selection.</summary>
		internal static bool IsFound => isAvailable != null;

		/// <summary>True when the platform has a primary selection.</summary>
		public static bool IsAvailable => isAvailable != null && isAvailable();

		/// <summary>The text last selected in any application, or null.</summary>
		public static string GetText() => IsAvailable ? getText() : null;

		/// <summary>Offers text as the primary selection; empty text is ignored.</summary>
		public static void SetText(string text)
		{
			if (!string.IsNullOrEmpty(text) && IsAvailable)
				setText(text);
		}
	}
}
