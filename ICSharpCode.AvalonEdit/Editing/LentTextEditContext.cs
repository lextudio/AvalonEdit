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
using System.Windows;

using LeXtudio.UI.Text.Core;

namespace ICSharpCode.AvalonEdit.Editing
{
	/// <summary>
	/// The text edit context of an OpenAvalon window, which the window lends to an editor. The two methods are found by
	/// reflection, so the editor needs no reference to OpenAvalon's platform layer; an older OpenAvalon does not have them,
	/// or lends nothing on X11.
	/// </summary>
	static class LentTextEditContext
	{
		static MethodInfo borrow;
		static MethodInfo giveBack;
		static bool lookedUp;

		/// <summary>True when both methods were found; false also while OpenAvalon's assembly is not loaded yet.</summary>
		internal static bool IsFound {
			get {
				if (!lookedUp) {
					Type type = Array.Find(AppDomain.CurrentDomain.GetAssemblies(), a => a.GetName().Name == "OpenAvalon.Wpf")
						?.GetType("System.Windows.Media.ProGPU.WpfPortableWindowActivation");
					lookedUp = type != null;
					borrow = type?.GetMethod("BorrowTextEditContext", new[] { typeof(object), typeof(object), typeof(Action) });
					giveBack = type?.GetMethod("ReturnTextEditContext", new[] { typeof(object), typeof(object) });
				}
				return borrow != null && giveBack != null;
			}
		}

		/// <summary>The attached context, or null where the window lends none: the editor then attaches its own.</summary>
		internal static CoreTextEditContext Borrow(Window window, object borrower, Action loanEnded)
		{
			try {
				return IsFound ? borrow.Invoke(null, new object[] { window, borrower, loanEnded }) as CoreTextEditContext : null;
			} catch (TargetInvocationException) {
				return null;
			}
		}

		/// <summary>Ends the loan. The window calls the action given to <see cref="Borrow"/> meanwhile.</summary>
		internal static void Return(Window window, object borrower)
		{
			try {
				giveBack?.Invoke(null, new object[] { window, borrower });
			} catch (TargetInvocationException) {
				// The window is closing.
			}
		}
	}
}
