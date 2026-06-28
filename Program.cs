using System.Drawing.Imaging;
using iText.Kernel.Pdf;
using iText.Kernel.Pdf.Xobject;
using iText.IO.Image;

class PdfCompressor
{
    public static void Compress(string inputPath, string outputPath)
    {
        var writerProps = new WriterProperties()
            .SetFullCompressionMode(true)
            .SetCompressionLevel(CompressionConstants.BEST_COMPRESSION)
            .UseSmartMode();

        using var reader = new PdfReader(inputPath);
        using var writer = new PdfWriter(outputPath, writerProps);
        using var pdf = new PdfDocument(reader, writer);

        for (int i = 1; i <= pdf.GetNumberOfPages(); i++)
        {
            var page = pdf.GetPage(i);
            var resources = page.GetResources();

            ProcessXObjects(resources, isInTextForm: false);
        }
    }

    static void ProcessXObjects(PdfResources resources, bool isInTextForm)
    {
        var xObjects = resources.GetResource(PdfName.XObject);

        if (xObjects is not PdfDictionary dict)
            return;

        foreach (var name in dict.KeySet().ToList())
        {
            var obj = dict.Get(name);

            if (obj is not PdfStream stream)
                continue;

            var subtype = stream.GetAsName(PdfName.Subtype);

            if (PdfName.Form.Equals(subtype))
            {
                var form = new PdfFormXObject(stream);
                var formResources = form.GetResources();

                bool containsText = FormContainsText(stream);

                if (formResources != null)
                {
                    ProcessXObjects(formResources, isInTextForm || containsText);
                }

                continue;
            }

            if (PdfName.Image.Equals(subtype))
            {
                if (isInTextForm)
                    continue;

                CompressImage(stream, dict, name);
            }
        }
    }

    // Heuristic: detects text-based form (Figma shadow/text groups)
    static bool FormContainsText(PdfStream stream)
    {
        try
        {
            var bytes = stream.GetBytes();
            var text = System.Text.Encoding.ASCII.GetString(bytes);

            return text.Contains("Tj") ||
                   text.Contains("TJ") ||
                   text.Contains("Tf");
        }
        catch
        {
            return false;
        }
    }

    static void CompressImage(PdfStream stream, PdfDictionary dict, PdfName name)
    {
        var existingSMask = stream.Get(PdfName.SMask);

        var image = new PdfImageXObject(stream);
        byte[] imageBytes = image.GetImageBytes();

        using var input = new MemoryStream(imageBytes);
        using var img = Image.FromStream(input);

        const int maxDimension = 1200;
        const long jpegQuality = 70L;

        double scale = Math.Min(
            (double)maxDimension / img.Width,
            (double)maxDimension / img.Height
        );

        scale = Math.Min(scale, 1.0);

        int newWidth = Math.Max(1, (int)(img.Width * scale));
        int newHeight = Math.Max(1, (int)(img.Height * scale));

        using var resized = new Bitmap(img, newWidth, newHeight);
        using var output = new MemoryStream();

        var encoder = GetJpegEncoder();
        var encoderParams = new EncoderParameters(1);
        encoderParams.Param[0] =
            new EncoderParameter(Encoder.Quality, jpegQuality);

        resized.Save(output, encoder, encoderParams);

        var imageData = ImageDataFactory.Create(output.ToArray());
        var newImage = new PdfImageXObject(imageData);

        // SMask is reapplied here so drop shadow transparency is preserved
        if (existingSMask != null)
            newImage.GetPdfObject().Put(PdfName.SMask, existingSMask);

        dict.Put(name, newImage.GetPdfObject());
    }

    static ImageCodecInfo GetJpegEncoder()
    {
        return ImageCodecInfo.GetImageDecoders()
            .First(codec => codec.FormatID == ImageFormat.Jpeg.Guid);
    }

    // Windows dialogs must run on an STA thread.
    // This helper runs an action on one and blocks until it completes, might rework later.
    static void RunOnStaThread(Action action)
    {
        var thread = new Thread(() =>
        {
            Application.EnableVisualStyles();
            action();
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
    }

    static string? PickInputFile()
    {
        string? result = null;

        RunOnStaThread(() =>
        {
            using var dlg = new OpenFileDialog
            {
                Title       = "Select a PDF to compress",
                Filter      = "PDF files (*.pdf)|*.pdf",
                Multiselect = false,
            };

            if (dlg.ShowDialog() == DialogResult.OK)
                result = dlg.FileName;
        });

        return result;
    }

    static string? PickOutputFolder(string inputPath)
    {
        string? result = null;

        RunOnStaThread(() =>
        {
            using var dlg = new FolderBrowserDialog
            {
                Description         = "Select output folder",
                UseDescriptionForTitle = true,          // shows title in Vista-style dialog
                SelectedPath        = Path.GetDirectoryName(inputPath) ?? "",
                ShowNewFolderButton = true,
            };

            if (dlg.ShowDialog() == DialogResult.OK)
                result = dlg.SelectedPath;
        });

        return result;
    }

    static string BuildOutputPath(string inputPath, string outputFolder)
    {
        string baseName  = Path.GetFileNameWithoutExtension(inputPath);
        string candidate = Path.Combine(outputFolder, $"{baseName}_compressed.pdf");

        // Avoid overwriting an existing file by appending a counter
        int counter = 1;
        while (File.Exists(candidate))
        {
            candidate = Path.Combine(outputFolder, $"{baseName}_compressed_{counter++}.pdf");
        }

        return candidate;
    }

    static void Main()
    {
        Console.WriteLine("=== PDF Compressor ===");
        Console.WriteLine();

        // Pick input file
        Console.WriteLine("Opening file picker...");
        string? inputPath = PickInputFile();

        if (inputPath is null)
        {
            Console.WriteLine("No file selected. Exiting.");
            return;
        }

        Console.WriteLine($"Input : {inputPath}");

        // Pick output folder
        Console.WriteLine("Opening folder picker...");
        string? outputFolder = PickOutputFolder(inputPath);

        if (outputFolder is null)
        {
            Console.WriteLine("No folder selected. Exiting.");
            return;
        }

        string outputPath = BuildOutputPath(inputPath, outputFolder);
        Console.WriteLine($"Output: {outputPath}");
        Console.WriteLine();

        // Compress
        try
        {
            long inputSize = new FileInfo(inputPath).Length;

            Console.WriteLine("Compressing started");
            Compress(inputPath, outputPath);

            long outputSize = new FileInfo(outputPath).Length;
            double savedPct = 100.0 * (1.0 - (double)outputSize / inputSize);

            Console.WriteLine($"Done! {inputSize / 1024} KB → {outputSize / 1024} KB  ({savedPct:F1}% smaller)");
            Console.WriteLine($"Saved to: {outputPath}");
        }
        catch (Exception ex)
        {
            Console.WriteLine($"Error during compression: {ex.Message}");
        }
    }
}