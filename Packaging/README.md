# LeXtudio.Editor: AvalonEdit for OpenAvalon

LeXtudio's build of [AvalonEdit](https://github.com/icsharpcode/AvalonEdit), the WPF text editor by ic#code, for
[OpenAvalon](https://github.com/lextudio/openavalon), the WPF implementation that runs on Windows, macOS and Linux.

This is not an official package of the AvalonEdit project. For programs on Microsoft's WPF use the
[AvalonEdit](https://www.nuget.org/packages/AvalonEdit) package of ic#code.

| Package | Contents |
|:--------|:---------|
| `LeXtudio.Editor.OpenAvalon` | The editor (`ICSharpCode.AvalonEdit.dll`, `net10.0`) |
| `LeXtudio.Editor.TextMate.OpenAvalon` | Highlighting with TextMate grammars, through TextMateSharp |

The assemblies and namespaces have the names of the original, so its
[documentation](http://avalonedit.net/documentation/) and XAML samples apply. Do not reference this package and
AvalonEdit in one program.

```xml
<Project Sdk="OpenAvalon.Sdk/12.0.0-preview.244">
  <PropertyGroup>
    <OutputType>WinExe</OutputType>
    <TargetFramework>net10.0</TargetFramework>
  </PropertyGroup>
  <ItemGroup>
    <PackageReference Include="LeXtudio.Editor.OpenAvalon" Version="6.3.1.*" />
  </ItemGroup>
</Project>
```

```xml
<Window xmlns:avalonedit="http://icsharpcode.net/sharpdevelop/avalonedit">
  <avalonedit:TextEditor SyntaxHighlighting="C#" ShowLineNumbers="True" />
</Window>
```

Please report faults of this build to [lextudio/AvalonEdit](https://github.com/lextudio/AvalonEdit).

AvalonEdit is copyright its contributors and distributed under the MIT License, see `LICENSE` in the package.
