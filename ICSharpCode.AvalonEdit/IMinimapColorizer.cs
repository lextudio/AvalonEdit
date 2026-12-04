using System.Collections.Generic;
using System.Windows.Media;

namespace ICSharpCode.AvalonEdit
{
	/// <summary>Provides syntax colors for a minimap line without affecting editor layout.</summary>
	public interface IMinimapColorizer
	{
		/// <summary>Returns the colored spans within a document line.</summary>
		IEnumerable<MinimapColorSpan> GetMinimapColors(int lineNumber);
	}

	/// <summary>A colored range of characters, relative to the start of a document line.</summary>
	public sealed class MinimapColorSpan
	{
		/// <summary>Creates a colored span.</summary>
		public MinimapColorSpan(int start, int length, Brush foreground)
		{
			Start = start;
			Length = length;
			Foreground = foreground;
		}
		/// <summary>Zero-based start offset within the line.</summary>
		public int Start { get; }
		/// <summary>Length in UTF-16 code units.</summary>
		public int Length { get; }
		/// <summary>Foreground brush.</summary>
		public Brush Foreground { get; }
	}
}
