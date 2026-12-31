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
using System.Windows;

namespace ICSharpCode.AvalonEdit.Utils
{
	/// <summary>
	/// Finds the part of the desktop a window beside the caret may use.
	/// </summary>
	static class ScreenArea
	{
		/// <summary>
		/// Gets the working area of the screen that shows the point. Both are in the units of Visual.PointToScreen, of
		/// which <paramref name="unit"/> make one device-independent unit (see GetScreenUnitsPerDip).
		/// </summary>
		public static Rect GetWorkingArea(Point pointOnScreen, double unit)
		{
			if (Win32.TryGetWorkingArea(pointOnScreen, out Rect area))
				return area;
			Rect workArea = SystemParameters.WorkArea;
			Rect primary = new Rect(0, 0, SystemParameters.PrimaryScreenWidth, SystemParameters.PrimaryScreenHeight);
			Rect all = new Rect(SystemParameters.VirtualScreenLeft, SystemParameters.VirtualScreenTop,
								SystemParameters.VirtualScreenWidth, SystemParameters.VirtualScreenHeight);
			area = Choose(new Point(pointOnScreen.X / unit, pointOnScreen.Y / unit), primary, workArea, all);
			return new Rect(area.X * unit, area.Y * unit, area.Width * unit, area.Height * unit);
		}

		/// <summary>
		/// WPF tells only the primary screen and the bounds of all screens together. A point outside the primary screen
		/// gets what lies on its side of that one: exactly the other screen when there are two side by side, and never
		/// less than the screen of the point when there are more.
		/// </summary>
		internal static Rect Choose(Point point, Rect primary, Rect workArea, Rect all)
		{
			if (!primary.Contains(workArea))
				primary = workArea; // the primary screen does not begin at the origin
			if (primary.Contains(point) || !all.Contains(point))
				return workArea;
			if (point.X >= primary.Right)
				return new Rect(new Point(primary.Right, all.Top), all.BottomRight);
			if (point.X < primary.Left)
				return new Rect(all.TopLeft, new Point(primary.Left, all.Bottom));
			if (point.Y < primary.Top)
				return new Rect(all.TopLeft, new Point(all.Right, primary.Top));
			return new Rect(new Point(all.Left, primary.Bottom), all.BottomRight);
		}
	}
}
