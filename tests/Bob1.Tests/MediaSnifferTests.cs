using Bob1.Modules.Media.Application;
using Bob1.Modules.Media.Domain;

namespace Bob1.Tests;

public class MediaSnifferTests
{
    private static byte[] Bytes(params int[] b) => b.Select(x => (byte)x).ToArray().Concat(new byte[16]).ToArray();
    private static byte[] Ascii(string s, int pad = 16) => System.Text.Encoding.ASCII.GetBytes(s).Concat(new byte[pad]).ToArray();

    [Fact]
    public void Pictures_are_recognised_by_their_first_bytes()
    {
        Assert.Equal((MediaKind.Image, "image/jpeg"), MediaSniffer.Detect(Bytes(0xFF, 0xD8, 0xFF, 0xE0))!.Value);
        Assert.Equal((MediaKind.Image, "image/png"), MediaSniffer.Detect(Bytes(0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A))!.Value);
        Assert.Equal((MediaKind.Image, "image/gif"), MediaSniffer.Detect(Ascii("GIF89a"))!.Value);
        Assert.Equal((MediaKind.Image, "image/webp"), MediaSniffer.Detect(Ascii("RIFF\0\0\0\0WEBPVP8 "))!.Value);
    }

    [Fact]
    public void Videos_and_pdf_are_recognised()
    {
        Assert.Equal((MediaKind.Video, "video/mp4"), MediaSniffer.Detect(Ascii("\0\0\0\u0018ftypisom"))!.Value);
        Assert.Equal((MediaKind.Video, "video/quicktime"), MediaSniffer.Detect(Ascii("\0\0\0\u0014ftypqt  "))!.Value);
        Assert.Equal((MediaKind.Video, "video/webm"), MediaSniffer.Detect(Bytes(0x1A, 0x45, 0xDF, 0xA3))!.Value);
        Assert.Equal((MediaKind.File, "application/pdf"), MediaSniffer.Detect(Ascii("%PDF-1.7"))!.Value);
    }

    [Fact]
    public void Anything_the_browser_could_run_is_refused()
    {
        Assert.Null(MediaSniffer.Detect(Ascii("<!DOCTYPE html><script>alert(1)</script>")));
        Assert.Null(MediaSniffer.Detect(Ascii("<svg xmlns=\"http://www.w3.org/2000/svg\" onload=\"alert(1)\"/>")));
        Assert.Null(MediaSniffer.Detect(Ascii("\0\0\0\u0018ftypheic")));   // HEIC picture: not a video
        Assert.Null(MediaSniffer.Detect(Bytes()));
    }

    [Fact]
    public void File_names_are_cleaned()
    {
        Assert.Equal("photo.jpg", MediaSniffer.CleanFileName("C:\\Users\\me\\photo.jpg", "image/jpeg"));
        Assert.Equal("passwd", MediaSniffer.CleanFileName("../../etc/passwd", "image/png"));
        Assert.Equal("fichier.png", MediaSniffer.CleanFileName("  ", "image/png"));
        Assert.Equal("fichier.mp4", MediaSniffer.CleanFileName(null, "video/mp4"));
        Assert.Equal("ab.jpg", MediaSniffer.CleanFileName("a\"b;\n.jpg", "image/jpeg"));
        Assert.Equal(100, MediaSniffer.CleanFileName(new string('x', 300) + ".jpg", "image/jpeg").Length);
    }
}

public class FileUploadRulesTests
{
    [Fact]
    public void Ordinary_documents_are_typed_from_their_extension()
    {
        Assert.Equal("application/vnd.openxmlformats-officedocument.wordprocessingml.document", MediaSniffer.ContentTypeForFileName("Convocation.DOCX"));
        Assert.Equal("application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", MediaSniffer.ContentTypeForFileName("planning.xlsx"));
        Assert.Equal("application/zip", MediaSniffer.ContentTypeForFileName("photos.zip"));
        Assert.Equal("text/csv", MediaSniffer.ContentTypeForFileName("licences.csv"));
    }

    [Fact]
    public void An_unknown_extension_is_an_opaque_download()
    {
        Assert.Equal("application/octet-stream", MediaSniffer.ContentTypeForFileName("notes.xyz"));
        Assert.Equal("application/octet-stream", MediaSniffer.ContentTypeForFileName("noextension"));
        Assert.Equal("application/octet-stream", MediaSniffer.ContentTypeForFileName(null));
    }

    [Fact]
    public void Programs_scripts_and_web_pages_are_refused()
    {
        Assert.True(MediaSniffer.IsBlockedFileName("setup.exe"));
        Assert.True(MediaSniffer.IsBlockedFileName("APP.APK"));
        Assert.True(MediaSniffer.IsBlockedFileName("page.html"));
        Assert.True(MediaSniffer.IsBlockedFileName("logo.svg"));
        Assert.True(MediaSniffer.IsBlockedFileName("run.js"));
        Assert.True(MediaSniffer.IsBlockedFileName("script.ps1"));
        Assert.False(MediaSniffer.IsBlockedFileName("rapport.docx"));
        Assert.False(MediaSniffer.IsBlockedFileName("photos.zip"));
        Assert.False(MediaSniffer.IsBlockedFileName("notes.txt"));
        Assert.False(MediaSniffer.IsBlockedFileName(null));
    }
}
