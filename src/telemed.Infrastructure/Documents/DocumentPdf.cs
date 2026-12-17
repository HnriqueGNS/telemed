using System.Globalization;
using PdfSharp;
using PdfSharp.Drawing;
using PdfSharp.Fonts;
using PdfSharp.Pdf;
using PdfSharp.Pdf.Annotations;
using PdfSharp.Pdf.Signatures;
using PdfSharp.WPFonts;
using QRCoder;
using telemed.Application.Documents;
using telemed.Domain.Entities;

namespace telemed.Infrastructure.Documents;

/// <summary>Dados que entram no PDF. O paciente vai só pelo nome (spec documentos, "PDF").</summary>
public sealed record DocumentPdfModel(
    string Type,
    DocumentData Content,
    string ClinicName,
    string? ClinicCnpj,
    string? ClinicAddress,
    string PatientName,
    string DoctorName,
    string Crm,
    string CrmState,
    string Specialty,
    DateTime IssuedAtUtc,
    DateTime AppointmentStartsAtUtc,
    DateTime AppointmentEndsAtUtc,
    string VerificationCode,
    string VerificationUrl,
    bool TestSignature);

/// <summary>Gera o PDF do documento e o assina (PAdES) com o PDFsharp, usando o CMS montado em <see cref="CmsSignature"/>.</summary>
public static class DocumentPdf
{
    private const double Margin = 56;
    private const double FooterHeight = 40;
    private static readonly CultureInfo PtBr = CultureInfo.GetCultureInfo("pt-BR");

    public static async Task<byte[]> CreateSignedAsync(DocumentPdfModel model, ISignerSession session, string signerName, CancellationToken ct = default)
    {
        Fonts.Ensure();
        var document = Build(model);
        using var output = new MemoryStream();
        DigitalSignatureHandler.ForDocument(document, new Signer(session, signerName, output, ct), new DigitalSignatureOptions
        {
            AppName = "Telemed",
            Reason = Title(model.Type),
            Location = "Brasil",
            PageIndex = document.PageCount - 1,
            Rectangle = new XRect(0, 0, 0, 0),
            AppearanceHandler = new NoAppearance()
        });

        await document.SaveAsync(output, false);
        return output.ToArray();
    }

    /// <summary>Formata o código em grupos de quatro (XXXX-XXXX-XXXX-XXXX).</summary>
    public static string FormatCode(string code) => string.Join('-', Enumerable.Range(0, code.Length / 4).Select(i => code.Substring(i * 4, 4)));

    public static string Title(string type) => type switch
    {
        MedicalDocumentTypes.Prescription => "Receita",
        MedicalDocumentTypes.Certificate => "Atestado médico",
        MedicalDocumentTypes.ExamRequest => "Pedido de exames",
        _ => "Documento"
    };

    private static PdfDocument Build(DocumentPdfModel m)
    {
        var document = new PdfDocument();
        document.Info.Title = Title(m.Type);
        document.Info.Creator = "Telemed";
        var layout = new Layout(document);

        // Cabeçalho da clínica.
        layout.Text(m.ClinicName, Font(14, bold: true));
        var clinicLine = string.Join(" · ", new[] { m.ClinicCnpj is { Length: 14 } c ? $"CNPJ {Convert.ToUInt64(c):00\\.000\\.000\\/0000\\-00}" : null, m.ClinicAddress }.Where(s => !string.IsNullOrWhiteSpace(s)));
        if (clinicLine.Length > 0) layout.Text(clinicLine, Font(9), XBrushes.DimGray);
        layout.Rule();
        layout.Space(10);
        layout.Text(Title(m.Type).ToUpper(PtBr), Font(16, bold: true));
        layout.Space(8);
        layout.Label("Paciente", m.PatientName);
        layout.Space(6);

        switch (m.Type)
        {
            case MedicalDocumentTypes.Prescription:
                Prescription(layout, m.Content.Prescription!);
                break;
            case MedicalDocumentTypes.Certificate:
                Certificate(layout, m, m.Content.Certificate!);
                break;
            case MedicalDocumentTypes.ExamRequest:
                Exams(layout, m.Content.ExamRequest!);
                break;
        }

        Signature(layout, m);
        layout.Finish();
        Footer(document, m);
        return document;
    }

    private static void Prescription(Layout layout, PrescriptionData p)
    {
        layout.Space(4);
        for (var i = 0; i < p.Items.Count; i++)
        {
            var item = p.Items[i];
            layout.Text($"{i + 1}. {item.Medication} — {item.Quantity}", Font(11, bold: true));
            layout.Text(item.Dosage, Font(11), indent: 16);
            layout.Space(6);
        }

        if (!string.IsNullOrWhiteSpace(p.Notes))
        {
            layout.Space(4);
            layout.Label("Orientações", p.Notes);
        }
    }

    private static void Certificate(Layout layout, DocumentPdfModel m, CertificateData c)
    {
        var day = ClinicTime.ToLocal(m.AppointmentStartsAtUtc);
        string text;
        if (c.Kind == CertificateKinds.Absence)
        {
            var days = c.Days!.Value;
            text = $"Atesto, para os devidos fins, que {m.PatientName} esteve sob meus cuidados em {day:dd/MM/yyyy} " +
                   $"e necessita de afastamento de suas atividades por {days} ({Extenso(days)}) dia{(days == 1 ? "" : "s")}, " +
                   $"a partir de {c.StartDate!.Value:dd/MM/yyyy}.";
        }
        else
        {
            var end = ClinicTime.ToLocal(m.AppointmentEndsAtUtc);
            text = $"Atesto, para os devidos fins, que {m.PatientName} compareceu a consulta médica em {day:dd/MM/yyyy}, " +
                   $"das {day:HH\\:mm} às {end:HH\\:mm}.";
        }

        layout.Text(text, Font(12), lineHeight: 1.5);
        if (c.CidAuthorized && !string.IsNullOrWhiteSpace(c.Cid10))
        {
            layout.Space(8);
            layout.Text($"CID-10: {c.Cid10} (informado com autorização do paciente).", Font(11));
        }

        if (!string.IsNullOrWhiteSpace(c.Notes))
        {
            layout.Space(8);
            layout.Label("Observações", c.Notes);
        }
    }

    private static void Exams(Layout layout, ExamRequestData e)
    {
        layout.Text("Solicito:", Font(11), XBrushes.DimGray);
        layout.Space(4);
        for (var i = 0; i < e.Exams.Count; i++)
        {
            layout.Text($"{i + 1}. {e.Exams[i]}", Font(11, bold: true));
            layout.Space(3);
        }

        if (!string.IsNullOrWhiteSpace(e.ClinicalIndication))
        {
            layout.Space(6);
            layout.Label("Indicação clínica", e.ClinicalIndication);
        }
    }

    /// <summary>Bloco do médico, da assinatura e da verificação, com o QR. Fica junto no fim do documento.</summary>
    private static void Signature(Layout layout, DocumentPdfModel m)
    {
        const double qrSize = 84;
        const double blockHeight = 170;
        layout.Space(24);
        layout.EnsureSpace(blockHeight);

        var issued = ClinicTime.ToLocal(m.IssuedAtUtc);
        layout.Text($"Emitido em {issued.ToString("dd 'de' MMMM 'de' yyyy 'às' HH:mm", PtBr)}.", Font(10), XBrushes.DimGray);
        layout.Space(16);
        var top = layout.Y;
        layout.Text(m.DoctorName, Font(12, bold: true), width: layout.Width - qrSize - 16);
        layout.Text($"CRM {m.Crm}/{m.CrmState} · {m.Specialty}", Font(10), width: layout.Width - qrSize - 16);
        layout.Space(6);
        layout.Text(m.TestSignature
                ? "Assinatura de TESTE, sem valor legal (ambiente de desenvolvimento, sem certificado ICP-Brasil)."
                : "Documento assinado digitalmente com certificado ICP-Brasil.",
            Font(9, bold: m.TestSignature), m.TestSignature ? XBrushes.DarkRed : XBrushes.Black, width: layout.Width - qrSize - 16);
        layout.Text($"Código de verificação: {FormatCode(m.VerificationCode)}", Font(9, bold: true), width: layout.Width - qrSize - 16);
        layout.Text($"Confira em {m.VerificationUrl}", Font(8), XBrushes.DimGray, width: layout.Width - qrSize - 16);
        layout.Text("A assinatura digital pode ser conferida em validar.iti.gov.br.", Font(8), XBrushes.DimGray, width: layout.Width - qrSize - 16);

        Qr(layout.Graphics, m.VerificationUrl, Margin + layout.Width - qrSize, top, qrSize);
    }

    private static void Footer(PdfDocument document, DocumentPdfModel m)
    {
        for (var i = 0; i < document.PageCount; i++)
        {
            var page = document.Pages[i];
            using var g = XGraphics.FromPdfPage(page, XGraphicsPdfPageOptions.Append);
            var y = page.Height.Point - Margin + 8;
            g.DrawLine(new XPen(XColors.LightGray, 0.5), Margin, y - 6, page.Width.Point - Margin, y - 6);
            g.DrawString($"{Title(m.Type)} · código {FormatCode(m.VerificationCode)}", Font(8), XBrushes.DimGray, new XPoint(Margin, y + 6));
            var pages = $"Página {i + 1} de {document.PageCount}";
            g.DrawString(pages, Font(8), XBrushes.DimGray, new XPoint(page.Width.Point - Margin - g.MeasureString(pages, Font(8)).Width, y + 6));
        }
    }

    /// <summary>QR desenhado em vetor (módulo a módulo), sem imagem.</summary>
    private static void Qr(XGraphics g, string url, double x, double y, double size)
    {
        using var generator = new QRCodeGenerator();
        using var data = generator.CreateQrCode(url, QRCodeGenerator.ECCLevel.M);
        var matrix = data.ModuleMatrix;
        var module = size / matrix.Count;
        for (var row = 0; row < matrix.Count; row++)
        {
            for (var col = 0; col < matrix.Count; col++)
            {
                if (matrix[row][col]) g.DrawRectangle(XBrushes.Black, x + col * module, y + row * module, module + 0.05, module + 0.05);
            }
        }
    }

    private static string Extenso(int n)
    {
        string[] unidades = ["zero", "um", "dois", "três", "quatro", "cinco", "seis", "sete", "oito", "nove", "dez", "onze", "doze", "treze", "quatorze", "quinze", "dezesseis", "dezessete", "dezoito", "dezenove"];
        string[] dezenas = ["", "", "vinte", "trinta", "quarenta", "cinquenta", "sessenta", "setenta", "oitenta", "noventa"];
        string[] centenas = ["", "cento", "duzentos", "trezentos"];
        if (n < 20) return unidades[n];
        if (n < 100) return dezenas[n / 10] + (n % 10 == 0 ? "" : " e " + unidades[n % 10]);
        if (n == 100) return "cem";
        return centenas[n / 100] + (n % 100 == 0 ? "" : " e " + Extenso(n % 100));
    }

    private static XFont Font(double size, bool bold = false) => new(Fonts.Family, size, bold ? XFontStyleEx.Bold : XFontStyleEx.Regular);

    /// <summary>Texto corrido com quebra de linha e de página.</summary>
    private sealed class Layout
    {
        private readonly PdfDocument _document;
        private PdfPage _page = default!;

        public Layout(PdfDocument document)
        {
            _document = document;
            NewPage();
        }

        public XGraphics Graphics { get; private set; } = default!;
        public double Y { get; private set; }
        public double Width => _page.Width.Point - 2 * Margin;
        private double Bottom => _page.Height.Point - Margin - FooterHeight;

        public void Space(double points) => Y += points;

        public void EnsureSpace(double points)
        {
            if (Y + points > Bottom) NewPage();
        }

        public void Rule()
        {
            Y += 6;
            Graphics.DrawLine(new XPen(XColors.Gray, 0.6), Margin, Y, Margin + Width, Y);
            Y += 4;
        }

        public void Label(string label, string? text)
        {
            Text(label, Font(9, bold: true), XBrushes.DimGray);
            Text(text ?? "", Font(11));
        }

        public void Text(string text, XFont font, XBrush? brush = null, double indent = 0, double? width = null, double lineHeight = 1.3)
        {
            var available = (width ?? Width) - indent;
            var height = font.Size * lineHeight;
            foreach (var paragraph in text.Replace("\r\n", "\n").Split('\n'))
            {
                foreach (var line in Wrap(paragraph, font, available))
                {
                    EnsureSpace(height);
                    Graphics.DrawString(line, font, brush ?? XBrushes.Black, new XRect(Margin + indent, Y, available, height), XStringFormats.TopLeft);
                    Y += height;
                }
            }
        }

        private IEnumerable<string> Wrap(string paragraph, XFont font, double width)
        {
            if (paragraph.Length == 0)
            {
                yield return "";
                yield break;
            }

            var line = "";
            foreach (var word in paragraph.Split(' '))
            {
                var candidate = line.Length == 0 ? word : line + " " + word;
                if (Graphics.MeasureString(candidate, font).Width <= width)
                {
                    line = candidate;
                    continue;
                }

                if (line.Length > 0) yield return line;
                line = word;

                // Palavra maior que a linha: quebra por caractere.
                while (Graphics.MeasureString(line, font).Width > width && line.Length > 1)
                {
                    var cut = line.Length - 1;
                    while (cut > 1 && Graphics.MeasureString(line[..cut], font).Width > width) cut--;
                    yield return line[..cut];
                    line = line[cut..];
                }
            }

            if (line.Length > 0) yield return line;
        }

        private void NewPage()
        {
            Graphics?.Dispose();
            _page = _document.AddPage();
            _page.Size = PageSize.A4;
            Graphics = XGraphics.FromPdfPage(_page);
            Y = Margin;
        }

        public void Finish() => Graphics?.Dispose();
    }

    /// <summary>Assinatura invisível: os dados do signatário já estão no bloco do documento.</summary>
    private sealed class NoAppearance : IAnnotationAppearanceHandler
    {
        public void DrawAppearance(XGraphics gfx, XRect rect) { }
    }

    /// <param name="output">O arquivo que o PDFsharp está gravando, para a troca do SubFilter antes do hash.</param>
    private sealed class Signer(ISignerSession session, string name, MemoryStream output, CancellationToken ct) : IDigitalSigner
    {
        public string CertificateName => name;

        /// <summary>Espaço reservado no PDF para o CMS (certificado, cadeia e assinatura).</summary>
        public Task<int> GetSignatureSizeAsync() => Task.FromResult(24 * 1024);

        public async Task<byte[]> GetSignatureAsync(Stream stream)
        {
            UsePadesSubFilter(output);

            // O RangedStream do PDFsharp chega com a posição no fim do arquivo e não aceita Seek (CopyToAsync tenta):
            // volta ao início pela Position e lê em blocos, de forma síncrona (é a leitura que ele implementa).
            stream.Position = 0;
            using var buffer = new MemoryStream();
            var chunk = new byte[81920];
            int read;
            while ((read = stream.Read(chunk, 0, chunk.Length)) > 0) buffer.Write(chunk, 0, read);
            return await CmsSignature.CreateAsync(buffer.ToArray(), session, ct);
        }
    }

    /// <summary>
    /// O PDFsharp grava SubFilter adbe.pkcs7.detached; o PAdES pede ETSI.CAdES.detached. Os dois nomes têm 19 bytes:
    /// a troca é feita no arquivo já escrito, antes do hash, sem mudar nenhum deslocamento (ByteRange e xref continuam certos).
    /// </summary>
    private static void UsePadesSubFilter(Stream pdf)
    {
        var from = System.Text.Encoding.ASCII.GetBytes("/SubFilter/adbe.pkcs7.detached");
        var to = System.Text.Encoding.ASCII.GetBytes("/SubFilter/ETSI.CAdES.detached");
        var bytes = new byte[pdf.Length];
        pdf.Position = 0;
        pdf.ReadExactly(bytes);
        var at = bytes.AsSpan().IndexOf(from);
        if (at < 0 || bytes.AsSpan(at + 1).IndexOf(from) >= 0)
        {
            throw new InvalidOperationException("SubFilter da assinatura não encontrado uma única vez no PDF.");
        }

        pdf.Position = at;
        pdf.Write(to);
        pdf.Position = pdf.Length;
    }

    /// <summary>Fontes Segoe WP embutidas no PDFsharp: o PDF sai igual no Windows e no contêiner Linux.</summary>
    private sealed class Fonts : IFontResolver
    {
        public const string Family = "Segoe WP";
        private static readonly Lock Sync = new();
        private static bool _ready;

        public static void Ensure()
        {
            lock (Sync)
            {
                if (_ready) return;
                GlobalFontSettings.FontResolver ??= new Fonts();
                _ready = true;
            }
        }

        public FontResolverInfo? ResolveTypeface(string familyName, bool bold, bool italic) => new(bold ? "SegoeWP-Bold" : "SegoeWP");

        public byte[]? GetFont(string faceName) => faceName == "SegoeWP-Bold" ? FontDataHelper.SegoeWPBold : FontDataHelper.SegoeWP;
    }
}
