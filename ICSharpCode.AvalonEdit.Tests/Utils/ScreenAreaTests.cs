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

using System.Windows;

using NUnit.Framework;

namespace ICSharpCode.AvalonEdit.Utils
{
	[TestFixture]
	public class ScreenAreaTests
	{
		static readonly Rect primary = new Rect(0, 0, 1600, 1000);
		static readonly Rect workArea = new Rect(0, 32, 1600, 968);

		// The second screen has the size of the primary one: at its right, its left, above and below it.
		[TestCase(1600, 0, 2100, 500)]
		[TestCase(-1600, 0, -500, 500)]
		[TestCase(0, -1000, 500, -300)]
		[TestCase(0, 1000, 500, 1300)]
		public void PointOnTheSecondScreenGetsThatScreen(double left, double top, double x, double y)
		{
			Rect second = new Rect(left, top, 1600, 1000);
			Rect all = Rect.Union(primary, second);
			Assert.That(ScreenArea.Choose(new Point(x, y), primary, workArea, all), Is.EqualTo(second));
			Assert.That(ScreenArea.Choose(new Point(500, 500), primary, workArea, all), Is.EqualTo(workArea));
		}

		[Test]
		public void PointBesideTheWorkingAreaStaysOnThePrimaryScreen()
		{
			Assert.That(ScreenArea.Choose(new Point(500, 10), primary, workArea, primary), Is.EqualTo(workArea));
		}

		[Test]
		public void PointOnNoScreenGetsThePrimaryOne()
		{
			Assert.That(ScreenArea.Choose(new Point(5000, 10), primary, workArea, primary), Is.EqualTo(workArea));
		}

		[Test]
		public void PrimaryScreenThatDoesNotBeginAtTheOrigin()
		{
			Rect right = new Rect(1600, 0, 1600, 1000);
			Rect all = new Rect(0, 0, 3200, 1000);
			Assert.That(ScreenArea.Choose(new Point(500, 200), primary, right, all), Is.EqualTo(primary));
		}

		[TestCase(1.0)]
		[TestCase(2.0)]
		public void WorkingAreaIsInTheUnitsOfThePoint(double unit)
		{
			if (System.OperatingSystem.IsWindows())
				Assert.Ignore("Windows is asked for the monitor itself.");
			Rect area = SystemParameters.WorkArea;
			Point inside = new Point((area.X + area.Width / 2) * unit, (area.Y + area.Height / 2) * unit);
			Assert.That(ScreenArea.GetWorkingArea(inside, unit),
						Is.EqualTo(new Rect(area.X * unit, area.Y * unit, area.Width * unit, area.Height * unit)));
		}
	}
}
