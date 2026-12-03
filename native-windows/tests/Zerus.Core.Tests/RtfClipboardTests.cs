using Zerus.Core.Editing;

namespace Zerus.Core.Tests;

public sealed class RtfClipboardTests
{
    private const string Header = @"{\rtf1\ansi\ansicpg1252\deff0{\fonttbl{\f0\fnil\fcharset0 Calibri;}{\f1\fnil\fcharset2 Symbol;}{\f2\fnil\fcharset204 Arial;}}{\colortbl ;\red255\green0\blue0;}{\*\generator Riched20 10.0;}\viewkind4\uc1 ";

    [Fact]
    public void ParagraphsAndInlineStylesBecomeMarkdown()
    {
        var markdown = RtfClipboard.Convert(Header + @"\pard\f0 Plain \b bold\b0  and \i italic\i0  and \ul under\ulnone  and \strike gone\strike0 .\par Second\line line\par}");
        Assert.Equal("Plain **bold** and *italic* and <u>under</u> and ~~gone~~.\n\nSecond\nline\n", markdown);
    }

    [Fact]
    public void ListsLinksAndEscapesAreRead()
    {
        var rtf = Header
            + @"{\pntext\f1\'B7\tab}{\*\pn\pnlvlblt\pnf1{\pntxtb\'B7}}\pard Apples\par"
            + @"{\pntext\f1\'B7\tab}Pears\par\pard"
            + @"{\pntext\f0 1.\tab}One\par{\pntext\f0 2.\tab}Two\par\pard "
            + @"See {\field{\*\fldinst{HYPERLINK ""https://example.com/a?b=1"" }}{\fldrslt{\ul site}}} now.\par "
            + @"Caf\'e9 \u8364?5 {\f2\'cf\'f0\'e8\'e2\'e5\'f2} \{x\}\par}";
        var markdown = RtfClipboard.Convert(rtf);
        Assert.Equal("- Apples\n- Pears\n\n1. One\n2. Two\n\nSee [site](https://example.com/a?b=1) now.\n\nCafé €5 Привет {x}\n", markdown);
    }

    [Fact]
    public void PicturesObjectsAndTablesOfFontsAreSkipped()
    {
        var markdown = RtfClipboard.Convert(Header + @"{\*\shppict{\pict\pngblip 89504e470d0a}}{\object\objemb{\*\objdata 0102}}Text\par}");
        Assert.Equal("Text\n", markdown);
        Assert.Throws<HtmlClipboardException>(() => RtfClipboard.Convert(Header + @"{\pict\pngblip 89504e}\par}"));
        Assert.Throws<HtmlClipboardException>(() => RtfClipboard.Convert("not rtf"));
    }

    [Fact]
    public void NonWebFieldsKeepOnlyTheirText()
    {
        var markdown = RtfClipboard.Convert(Header + @"{\field{\*\fldinst{HYPERLINK ""file:///C:/secret.txt""}}{\fldrslt{local}}} and {\field{\*\fldinst PAGE}{\fldrslt 3}}\par}");
        Assert.Equal("local and 3\n", markdown);
    }
}
