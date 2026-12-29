// Copyright (c) 2025 AlphaSierraPapa for the SharpDevelop Team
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

using System.Linq;
using System.Windows;
using System.Windows.Media;

using ICSharpCode.AvalonEdit.Document;

using NUnit.Framework;

namespace ICSharpCode.AvalonEdit.Rendering
{
	[TestFixture]
	public class ColorizingTransformerTests
	{
		sealed class PartColorizer : DocumentColorizingTransformer
		{
			readonly (int Start, int End, Brush Brush)[] parts;

			public PartColorizer(params (int Start, int End, Brush Brush)[] parts) => this.parts = parts;

			protected override void ColorizeLine(DocumentLine line)
			{
				foreach (var part in parts)
					ChangeLinePart(part.Start, part.End, element => element.TextRunProperties.SetForegroundBrush(part.Brush));
			}
		}

		// The elements of the only line as "length:color".
		static string Colorize(string text, params (int Start, int End, Brush Brush)[] parts)
		{
			var textView = new TextView { Document = new TextDocument(text) };
			textView.LineTransformers.Add(new PartColorizer(parts));
			textView.Measure(new Size(400, 400));
			textView.Arrange(new Rect(0, 0, 400, 400));
			var line = textView.GetOrConstructVisualLine(textView.Document.GetLineByNumber(1));
			int start = 0;
			foreach (var element in line.Elements) {
				Assert.That(start > 0 && start < text.Length && char.IsSurrogatePair(text, start - 1), Is.False, "split at " + start);
				start += element.DocumentLength;
			}
			return string.Join(" ", line.Elements.Select(e => e.DocumentLength + ":" + Name(e.TextRunProperties.ForegroundBrush)));
		}

		static string Name(Brush brush) => brush == Brushes.Red ? "red" : brush == Brushes.Blue ? "blue" : "-";

		[Test]
		public void PartsAreSplitAtTheirEnds()
		{
			Assert.That(Colorize("abcd", (1, 3, Brushes.Red)), Is.EqualTo("1:- 2:red 1:-"));
		}

		[Test]
		public void PairColoredByHalvesTakesTheColorOfTheFirst()
		{
			Assert.That(Colorize("a\U0001F600b", (1, 2, Brushes.Red), (2, 3, Brushes.Blue)), Is.EqualTo("1:- 2:red 1:-"));
		}

		[Test]
		public void PartThatBeginsInAPairBeginsAfterIt()
		{
			Assert.That(Colorize("a\U00020000bc", (2, 4, Brushes.Red)), Is.EqualTo("3:- 1:red 1:-"));
		}

		[Test]
		public void PartThatEndsInAPairEndsAfterIt()
		{
			Assert.That(Colorize("ab\U00020000c", (1, 3, Brushes.Red)), Is.EqualTo("1:- 3:red 1:-"));
		}

		[Test]
		public void PairsNextToEachOtherAreSeparated()
		{
			Assert.That(Colorize("\U0001F600\U0001F601", (0, 2, Brushes.Red), (2, 4, Brushes.Blue)), Is.EqualTo("2:red 2:blue"));
		}

		[Test]
		public void HalvesWithoutAPartnerAreSplitLikeOtherText()
		{
			Assert.That(Colorize("a\uD83Db", (1, 2, Brushes.Red)), Is.EqualTo("1:- 1:red 1:-"));
		}
	}
}
