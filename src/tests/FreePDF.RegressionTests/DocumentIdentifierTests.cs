// The file identifiers (/ID) of a document opened in Modify mode. The first identifier stays and the second one is
// new (ISO 32000-1, 14.4). RC4 and AES-128 keys are made from the first identifier, so a save that keeps the file's
// encryption must keep it as the file had it. Original fixtures; MIT, see LICENSE.
using System.Text.RegularExpressions;
using PdfSharp.Drawing;
using PdfSharp.Pdf;
using PdfSharp.Pdf.IO;
using Xunit;

namespace FreePDF.RegressionTests;

public class DocumentIdentifierTests
{
    public enum Encryption { None, Rc4, Aes128, Aes256 }

    // A one-page PDF with a filled rectangle. With keepIdentifiers false it has no /ID, and an RC4 or AES-128 key is
    // made from an empty identifier.
    static byte[] OnePage(Encryption encryption, bool keepIdentifiers = true)
    {
        using var document = new PdfDocument();
        // The splices below edit the file as text; Debug builds default to the verbose layout with comments.
        document.Options.Layout = PdfWriterLayout.Compact;
        var page = document.AddPage();
        using (var graphics = XGraphics.FromPdfPage(page))
            graphics.DrawRectangle(XBrushes.Red, 10, 10, 50, 50);
        switch (encryption)
        {
            case Encryption.Rc4: document.SecurityHandler.SetEncryptionToV2With128Bits(); break;
            case Encryption.Aes128: document.SecurityHandler.SetEncryptionToV4UsingAES(); break;
            case Encryption.Aes256: document.SecurityHandler.SetEncryptionToV5(); break;
        }
        if (encryption != Encryption.None)
        {
            document.SecuritySettings.UserPassword = "user";
            document.SecuritySettings.OwnerPassword = "owner";
        }
        // An empty first identifier gives the key that a file without /ID has; the /ID is taken out after the save.
        if (!keepIdentifiers)
            document.Internals.FirstDocumentID = "";
        using var stream = new MemoryStream();
        document.Save(stream);
        return keepIdentifiers ? stream.ToArray() : WithoutIdentifiers(stream.ToArray());
    }

    static readonly Regex Identifiers = new(@"/ID\s*\[\s*<([0-9A-Fa-f]*)>\s*<([0-9A-Fa-f]*)>\s*\]");

    // The same file without /ID. Only the trailer, after the cross-reference table, changes.
    static byte[] WithoutIdentifiers(byte[] file)
    {
        var text = TestPdf.Latin1.GetString(file);
        var trailerAt = text.LastIndexOf("trailer", StringComparison.Ordinal);
        var trailer = text.Substring(trailerAt);
        Assert.Matches(Identifiers, trailer);
        return TestPdf.Latin1.GetBytes(text.Substring(0, trailerAt) + Identifiers.Replace(trailer, "", 1));
    }

    // The identifiers in the trailer, as hex.
    static (string First, string Second) TrailerIdentifiers(byte[] file)
    {
        var text = TestPdf.Latin1.GetString(file);
        var match = Identifiers.Match(text, text.LastIndexOf("trailer", StringComparison.Ordinal));
        Assert.True(match.Success, "Expected /ID in the trailer.");
        return (match.Groups[1].Value.ToUpperInvariant(), match.Groups[2].Value.ToUpperInvariant());
    }

    // The same file with an empty second identifier. Only the trailer, after the cross-reference table, changes.
    static byte[] WithAnEmptySecondIdentifier(byte[] file)
    {
        var text = TestPdf.Latin1.GetString(file);
        var trailerAt = text.LastIndexOf("trailer", StringComparison.Ordinal);
        var trailer = text.Substring(trailerAt);
        Assert.Matches(Identifiers, trailer);
        trailer = Identifiers.Replace(trailer, match => $"/ID[<{match.Groups[1].Value}><>]", 1);
        return TestPdf.Latin1.GetBytes(text.Substring(0, trailerAt) + trailer);
    }

    static string Content(PdfDocument document) =>
        TestPdf.Latin1.GetString(document.Pages[0].Contents.Elements.GetDictionary(0)!.Stream!.UnfilteredValue);

    static byte[] SaveWithItsEncryption(byte[] file)
    {
        using var saved = new MemoryStream();
        using (var editing = PdfReader.Open(new MemoryStream(file), "owner", PdfDocumentOpenMode.Modify,
                   new PdfReaderOptions { DoNotResetEncryption = true }))
        {
            editing.Info.Title = "Saved again";
            editing.Save(saved);
        }
        return saved.ToArray();
    }

    // The save replaced both identifiers but kept the key made from the first one, so the file no longer opened.
    [Theory]
    [InlineData(Encryption.Rc4)]
    [InlineData(Encryption.Aes128)]
    [InlineData(Encryption.Aes256)]
    public void A_file_with_an_empty_second_identifier_is_saved_with_its_encryption_and_opens(Encryption encryption)
    {
        var file = WithAnEmptySecondIdentifier(OnePage(encryption));
        using (var reading = PdfReader.Open(new MemoryStream(file), "user", PdfDocumentOpenMode.Import))
            Assert.Contains(" re", Content(reading));

        var saved = SaveWithItsEncryption(file);

        Assert.Throws<PdfReaderException>(() => PdfReader.Open(new MemoryStream(saved), PdfDocumentOpenMode.Import));
        using var reopened = PdfReader.Open(new MemoryStream(saved), "user", PdfDocumentOpenMode.Import);
        Assert.Contains(" re", Content(reopened));
        Assert.Equal("Saved again", reopened.Info.Title);
        Assert.Equal(TrailerIdentifiers(file).First, TrailerIdentifiers(saved).First);
    }

    // Without /ID the key is made from an empty identifier; a new first identifier made every password fail.
    [Theory]
    [InlineData(Encryption.Rc4)]
    [InlineData(Encryption.Aes128)]
    public void A_file_without_identifiers_is_saved_with_its_encryption_and_opens(Encryption encryption)
    {
        var file = OnePage(encryption, keepIdentifiers: false);
        var text = TestPdf.Latin1.GetString(file);
        Assert.DoesNotContain("/ID", text.Substring(text.LastIndexOf("trailer", StringComparison.Ordinal)));
        using (var reading = PdfReader.Open(new MemoryStream(file), "user", PdfDocumentOpenMode.Import))
            Assert.Contains(" re", Content(reading));

        var saved = SaveWithItsEncryption(file);

        Assert.Throws<PdfReaderException>(() => PdfReader.Open(new MemoryStream(saved), PdfDocumentOpenMode.Import));
        using var reopened = PdfReader.Open(new MemoryStream(saved), "user", PdfDocumentOpenMode.Import);
        Assert.Contains(" re", Content(reopened));
        Assert.Equal("Saved again", reopened.Info.Title);
    }

    // A file without encryption whose /ID is an indirect array, saved with new encryption. The array was kept and
    // written as an encrypted object, which a reader needs before it can decrypt anything; an identifier of only a byte
    // order mark was read as an empty Unicode string and written without its bytes, while the key was made from them.
    [Theory]
    [InlineData(Encryption.Rc4, "00112233445566778899AABBCCDDEEFF")]
    [InlineData(Encryption.Aes128, "00112233445566778899AABBCCDDEEFF")]
    [InlineData(Encryption.Rc4, "FEFF")]
    [InlineData(Encryption.Aes128, "FEFF")]
    public void A_file_whose_identifiers_are_an_object_of_their_own_is_encrypted_and_opens(Encryption encryption, string first)
    {
        var file = TestPdf.Create(new[] {
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 240 200] >>",
            "<< /Subject (kept) >>",
            $"[<{first}> <>]",
        }, _ => "/Info 4 0 R /ID 5 0 R");

        using var saved = new MemoryStream();
        using (var editing = PdfReader.Open(new MemoryStream(file), PdfDocumentOpenMode.Modify))
        {
            if (encryption == Encryption.Rc4)
                editing.SecurityHandler.SetEncryptionToV2With128Bits();
            else
                editing.SecurityHandler.SetEncryptionToV4UsingAES();
            editing.SecuritySettings.UserPassword = "user";
            editing.SecuritySettings.OwnerPassword = "owner";
            editing.Save(saved);
        }

        Assert.Throws<PdfReaderException>(() => PdfReader.Open(new MemoryStream(saved.ToArray()), PdfDocumentOpenMode.Import));
        using var reopened = PdfReader.Open(new MemoryStream(saved.ToArray()), "user", PdfDocumentOpenMode.Import);
        Assert.Equal("kept", reopened.Info.Subject);
        Assert.Equal(first, TrailerIdentifiers(saved.ToArray()).First);
    }

    [Fact]
    public void A_saved_file_keeps_its_first_identifier_and_gets_a_new_second_one_when_the_second_is_empty()
    {
        var file = WithAnEmptySecondIdentifier(OnePage(Encryption.None));

        using var saved = new MemoryStream();
        using (var editing = PdfReader.Open(new MemoryStream(file), PdfDocumentOpenMode.Modify))
            editing.Save(saved);

        var (first, second) = TrailerIdentifiers(saved.ToArray());
        Assert.Equal(TrailerIdentifiers(file).First, first);
        Assert.NotEqual("", second);
        Assert.NotEqual(first, second);
    }

    [Fact]
    public void A_saved_file_keeps_its_first_identifier_and_gets_a_new_second_one()
    {
        var file = OnePage(Encryption.None);

        using var saved = new MemoryStream();
        using (var editing = PdfReader.Open(new MemoryStream(file), PdfDocumentOpenMode.Modify))
            editing.Save(saved);

        var (first, second) = TrailerIdentifiers(saved.ToArray());
        Assert.Equal(TrailerIdentifiers(file).First, first);
        Assert.NotEqual(TrailerIdentifiers(file).Second, second);
    }

    [Fact]
    public void A_saved_file_without_identifiers_gets_two()
    {
        var file = OnePage(Encryption.None, keepIdentifiers: false);

        using var saved = new MemoryStream();
        using (var editing = PdfReader.Open(new MemoryStream(file), PdfDocumentOpenMode.Modify))
            editing.Save(saved);

        var (first, second) = TrailerIdentifiers(saved.ToArray());
        Assert.Equal(32, first.Length);
        Assert.Equal(32, second.Length);
    }
}
