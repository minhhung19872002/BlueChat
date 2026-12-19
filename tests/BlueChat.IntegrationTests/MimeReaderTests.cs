using System.Text;
using BlueChat.Infrastructure.Mail;

namespace BlueChat.IntegrationTests;

/// <summary>The reader of received e-mail (T-754): HTML-only bodies, RFC 2231 file names, inline images, nested multiparts, bad input.</summary>
public sealed class MimeReaderTests
{
    [Fact]
    public void An_html_only_mail_reads_as_text_without_scripts()
    {
        var mail = MimeReader.Read(Encoding.UTF8.GetBytes(
            "From: \"Lê Anh\" <anh@example.vn>\r\nSubject: =?utf-8?Q?Th=C3=B4ng_b=C3=A1o?=\r\nContent-Type: text/html; charset=utf-8\r\n\r\n" +
            "<html><head><style>p{}</style></head><body><p>Hello&nbsp;<b>team</b></p><script>alert(1)</script><p>Line&amp;two</p></body></html>"));
        (mail.FromAddress, mail.FromName, mail.Subject).Should().Be(("anh@example.vn", "Lê Anh", "Thông báo"));
        mail.Text.Should().Be("Hello team\nLine&two");
    }

    [Fact]
    public void Nested_parts_give_the_plain_text_the_files_and_the_inline_images()
    {
        var png = Convert.ToBase64String([0x89, 0x50, 0x4E, 0x47]);
        var raw = "From: a@b.test\r\nSubject: Files\r\nContent-Type: multipart/mixed; boundary=outer\r\n\r\n" +
            "--outer\r\nContent-Type: multipart/related; boundary=\"inner\"\r\n\r\n" +
            "--inner\r\nContent-Type: multipart/alternative; boundary=alt\r\n\r\n" +
            "--alt\r\nContent-Type: text/plain\r\n\r\nPlain body\r\n--alt\r\nContent-Type: text/html\r\n\r\n<p>Html body</p>\r\n--alt--\r\n" +
            $"--inner\r\nContent-Type: image/png\r\nContent-ID: <logo>\r\nContent-Transfer-Encoding: base64\r\n\r\n{png}\r\n--inner--\r\n" +
            "--outer\r\nContent-Type: application/pdf\r\nContent-Disposition: attachment;\r\n filename*0*=utf-8''B%C3%A1o%20;\r\n filename*1=\"gi\u00e1.pdf\"\r\n" +
            "Content-Transfer-Encoding: base64\r\n\r\nJVBERg==\r\n--outer--\r\n";
        var mail = MimeReader.Read(Encoding.UTF8.GetBytes(raw));
        mail.Text.Should().Be("Plain body");
        mail.Files.Select(f => (f.Name, f.ContentType, f.Inline, f.Content.Length)).Should().Equal(("attachment", "image/png", true, 4), ("Báo giá.pdf", "application/pdf", false, 4));
    }

    [Fact]
    public void Input_without_headers_is_refused()
    {
        var act = () => MimeReader.Read("\r\njust a body"u8.ToArray());
        act.Should().Throw<FormatException>();
    }
}
