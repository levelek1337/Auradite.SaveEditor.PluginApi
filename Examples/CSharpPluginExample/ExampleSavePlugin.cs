using System;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Forms;
using Auradite.PluginApi;
using CompressionHelper;
using SqliteHelper;

namespace CSharpPluginExample
{
    /// <summary>
    /// Complete C# 7.3 / .NET 4.8 example plugin demonstrating all ISavePlugin, ISavePluginUi,
    /// SaveContext, MemoryStream, and ISaveHost calls exposed by Auradite.SaveEditor.PluginApi.
    /// Build this DLL and copy it to C:\Auradite\SaveEditor\Plugins\{TitleId}\.
    /// </summary>
    [SavePlugin]
    public sealed class ExampleSavePlugin : ISavePlugin, ISavePluginUi
    {
        private ISaveHost _host;
        private ExampleEditorControl _activeControl;

        public void Initialize(ISaveHost host)
        {
            _host = host;
            if (_host != null)
            {
                _host.Log("Initialized CSharpPluginExample.");
            }
        }

        public bool CanHandle(SaveContext context)
        {
            return context != null && (context.RawData != null || context.RawStream != null);
        }

        public PluginDecodeResult Decode(SaveContext context)
        {
            // Demonstrate reading via MemoryStream without modifying Auradite's backing buffer.
            byte[] rawBytes;
            using (MemoryStream rawMs = context.OpenRawMemoryStream())
            {
                rawBytes = rawMs.ToArray();
            }

            if (LooksLikeUtf8Text(rawBytes))
            {
                string text = Encoding.UTF8.GetString(rawBytes);
                string trimmed = text.TrimStart('\uFEFF', ' ', '\t', '\r', '\n');
                if (trimmed.StartsWith("{") || trimmed.StartsWith("["))
                {
                    return PluginDecodeResult.OkJson(
                        jsonText: text,
                        decodedBytes: rawBytes,
                        formatLabel: "Example JSON",
                        statusMessage: "Decoded JSON via CSharpPluginExample.",
                        state: rawBytes);
                }

                return PluginDecodeResult.OkText(
                    displayText: text,
                    decodedBytes: rawBytes,
                    formatLabel: "Example Text",
                    statusMessage: "Decoded text via CSharpPluginExample.",
                    state: rawBytes);
            }

            return PluginDecodeResult.OkStream(
                decodedStream: new MemoryStream(rawBytes, writable: false),
                displayText: string.Format(
                    CultureInfo.InvariantCulture,
                    "Binary blob '{0}' ({1:N0} bytes) | TitleId={2}",
                    context.BlobName,
                    rawBytes.Length,
                    context.TitleIdHex),
                displayMode: PluginDisplayMode.RawBinary,
                formatLabel: "Example Binary",
                statusMessage: "Opened binary blob via CSharpPluginExample.",
                state: rawBytes);
        }

        public PluginEncodeResult Encode(SaveContext context, string editedText, byte[] editedBytes, object state)
        {
            byte[] payload = editedBytes;
            if (payload == null && !string.IsNullOrEmpty(editedText))
                payload = Encoding.UTF8.GetBytes(editedText);
            if (payload == null)
                payload = state as byte[] ?? new byte[0];

            // Either PluginEncodeResult.Ok(byte[]) or PluginEncodeResult.OkStream(MemoryStream) may be returned.
            return PluginEncodeResult.OkStream(
                new MemoryStream(payload, writable: false),
                "Encoded via CSharpPluginExample (" + payload.Length + " bytes).");
        }

        public bool HasCustomUi(SaveContext context)
        {
            return context != null;
        }

        public void ShowCustomUi(SaveContext context, PluginDecodeResult decodeResult)
        {
            CloseCustomUi();
            _activeControl = new ExampleEditorControl(_host, context, decodeResult);
            _host?.ShowPluginControl(_activeControl);
        }

        public void CloseCustomUi()
        {
            if (_activeControl != null)
            {
                try
                {
                    if (!_activeControl.IsDisposed)
                        _activeControl.Dispose();
                }
                catch { }
                _activeControl = null;
            }
        }

        internal static string FormatXuidHex(string decimalXuid)
        {
            ulong xuidVal;
            if (!string.IsNullOrWhiteSpace(decimalXuid) &&
                ulong.TryParse(decimalXuid.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out xuidVal) &&
                xuidVal != 0)
            {
                return "0x" + xuidVal.ToString("X16");
            }
            return "(none)";
        }

        private static bool LooksLikeUtf8Text(byte[] data)
        {
            if (data == null || data.Length == 0)
                return false;
            int len = Math.Min(data.Length, 4096);
            for (int i = 0; i < len; i++)
            {
                byte b = data[i];
                if (b == 0) return false;
                if (b < 0x09 || (b > 0x0D && b < 0x20)) return false;
            }
            return true;
        }
    }

    internal sealed class ExampleEditorControl : UserControl
    {
        private static readonly Color BgBlack = Color.Black;
        private static readonly Color DarkBg = Color.FromArgb(12, 12, 16);
        private static readonly Color Cyan = Color.FromArgb(0, 210, 255);
        private static readonly Color Lime = Color.LimeGreen;
        private static readonly Color Amber = Color.FromArgb(255, 198, 120);

        private readonly ISaveHost _host;
        private readonly SaveContext _context;
        private byte[] _workingBytes;
        private readonly RichTextBox _editor;
        private readonly Label _lblInfo;
        private readonly bool _isTextMode;

        public ExampleEditorControl(ISaveHost host, SaveContext context, PluginDecodeResult decodeResult)
        {
            _host = host;
            _context = context;
            _workingBytes = decodeResult?.DecodedBytes ?? context?.RawData ?? new byte[0];

            int w = host != null && host.PluginUiWidth > 0 ? host.PluginUiWidth : 610;
            int h = host != null && host.PluginUiHeight > 0 ? host.PluginUiHeight : 254;

            SuspendLayout();
            AutoScaleMode = AutoScaleMode.None;
            BackColor = BgBlack;
            ForeColor = Color.White;
            Font = new Font("Segoe UI", 8F);
            Size = new Size(w, h);

            var lblHeader = new Label
            {
                Text = "AURADITE C# PLUGIN EXAMPLE",
                ForeColor = Cyan,
                Font = new Font("Segoe UI", 9F, FontStyle.Bold),
                Location = new Point(4, 4),
                Size = new Size(340, 22)
            };

            var btnStdUi = CreateButton("Standard Editor", w - 118, 2, 114, 24, Amber);
            btnStdUi.Anchor = AnchorStyles.Top | AnchorStyles.Right;
            btnStdUi.Click += (s, e) => _host?.HidePluginUi();

            string xuidDec = !string.IsNullOrWhiteSpace(host?.CurrentUserXuid)
                ? host.CurrentUserXuid
                : (context?.UserXuid ?? "(none)");
            string xuidHex = ExampleSavePlugin.FormatXuidHex(xuidDec);

            _lblInfo = new Label
            {
                BackColor = DarkBg,
                BorderStyle = BorderStyle.FixedSingle,
                ForeColor = Color.FromArgb(200, 225, 245),
                Font = new Font("Consolas", 7.75F),
                Location = new Point(4, 30),
                Size = new Size(216, h - 104),
                Anchor = AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Left,
                Padding = new Padding(4),
                Text = string.Format(
                    CultureInfo.InvariantCulture,
                    "Game:     {0}\r\n" +
                    "TitleId:  {1}\r\n" +
                    "Decimal:  {2}\r\n" +
                    "Blob:     {3}\r\n" +
                    "XUID:     {4}\r\n" +
                    "XUID Hex: {5}\r\n" +
                    "UI Size:  {6}x{7}\r\n" +
                    "Bytes:    {8:N0}\r\n" +
                    "HWND:     0x{9:X}",
                    host?.CurrentGameName ?? context?.GameName ?? "-",
                    host?.CurrentTitleIdHex ?? context?.TitleIdHex ?? "-",
                    host?.CurrentTitleIdDecimal ?? context?.TitleIdDecimal ?? "-",
                    context?.BlobName ?? "-",
                    xuidDec,
                    xuidHex,
                    w, h,
                    _workingBytes.Length,
                    host != null ? host.PluginUiHostHandle.ToInt64() : 0L)
            };

            _editor = new RichTextBox
            {
                BackColor = DarkBg,
                ForeColor = Color.FromArgb(220, 240, 255),
                BorderStyle = BorderStyle.FixedSingle,
                Font = new Font("Consolas", 8F),
                Location = new Point(226, 30),
                Size = new Size(w - 230, h - 66),
                Anchor = AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right,
                WordWrap = false
            };

            if (decodeResult != null && decodeResult.DisplayMode != PluginDisplayMode.RawBinary && !string.IsNullOrEmpty(decodeResult.DisplayText))
            {
                _isTextMode = true;
                _editor.Text = decodeResult.DisplayText;
            }
            else
            {
                _editor.Text = BitConverter.ToString(_workingBytes, 0, Math.Min(_workingBytes.Length, 128)).Replace("-", " ");
            }

            var btnPing = CreateButton("Ping Status", 4, h - 68, 105, 28, Cyan);
            btnPing.Anchor = AnchorStyles.Bottom | AnchorStyles.Left;
            btnPing.Click += (s, e) => DemoHostQueries();

            var btnCommit = CreateButton("Apply Local", 115, h - 68, 105, 28, Cyan);
            btnCommit.Anchor = AnchorStyles.Bottom | AnchorStyles.Left;
            btnCommit.Click += (s, e) => ApplyLocal();

            var btnSave = CreateButton("Save && Upload", w - 160, h - 32, 156, 28, Lime);
            btnSave.Anchor = AnchorStyles.Bottom | AnchorStyles.Right;
            btnSave.Click += async (s, e) => await SaveAndUploadAsync();

            Controls.AddRange(new Control[] { lblHeader, btnStdUi, _lblInfo, _editor, btnPing, btnCommit, btnSave });
            ResumeLayout(false);
        }

        private void DemoHostQueries()
        {
            if (_host == null)
                return;

            // Example of using CompressionHelper and SqliteHelper via ISaveHost:
            CompressionFacade compression = _host.GetHelper<CompressionFacade>();
            if (compression != null && _workingBytes.Length > 0)
            {
                CompressionKind kind = compression.DetectFormat(_workingBytes);
                byte[] unpacked;
                if (kind != CompressionKind.Unknown && compression.TryDecompressAuto(_workingBytes, out unpacked, out kind))
                {
                    _host.Log("CompressionHelper detected " + kind + " (" + unpacked.Length + " bytes unpacked)");
                }
            }

            SqliteHelperFacade sqlite = _host.GetHelper<SqliteHelperFacade>();
            if (sqlite != null && sqlite.IsSqlite(_workingBytes))
            {
                using (SqliteSession db = SqliteSession.Open(_workingBytes))
                {
                    _host.Log("SqliteHelper tables: " + string.Join(", ", db.GetTableNames()));
                }
            }

            using (MemoryStream sibling = _context != null ? _host.OpenSiblingBlobStream(_context.BlobName) : null)
            {
                long siblingLen = sibling != null ? sibling.Length : 0;
                _host.Log("HelpersDir=" + _host.HelpersDirectory + ", SiblingBytes=" + siblingLen);
            }

            _host.SetStatus(
                string.Format(
                    CultureInfo.InvariantCulture,
                    "XUID={0} ({1}) | Panel={2}x{3}",
                    _host.CurrentUserXuid,
                    ExampleSavePlugin.FormatXuidHex(_host.CurrentUserXuid),
                    _host.PluginUiWidth,
                    _host.PluginUiHeight));
        }

        private byte[] CollectCurrentBytes()
        {
            if (_isTextMode)
                _workingBytes = Encoding.UTF8.GetBytes(_editor.Text ?? string.Empty);
            return _workingBytes;
        }

        private void ApplyLocal()
        {
            if (_host == null)
                return;

            if (_isTextMode)
            {
                _host.CommitEditedText(_editor.Text ?? string.Empty);
                return;
            }

            using (var ms = new MemoryStream(CollectCurrentBytes(), writable: false))
            {
                _host.CommitEditedStream(ms);
            }
            _host.SetStatus("Committed changes locally via CommitEditedStream.");
        }

        private async Task SaveAndUploadAsync()
        {
            if (_host == null)
                return;

            using (var ms = new MemoryStream(CollectCurrentBytes(), writable: false))
            {
                await _host.SaveAndUploadStreamAsync(ms);
            }
        }

        private static Button CreateButton(string text, int x, int y, int w, int h, Color accent)
        {
            return new Button
            {
                Text = text,
                Location = new Point(x, y),
                Size = new Size(w, h),
                FlatStyle = FlatStyle.Flat,
                BackColor = BgBlack,
                ForeColor = accent,
                Font = new Font("Segoe UI", 8F, FontStyle.Bold),
                FlatAppearance = { BorderColor = accent, BorderSize = 1 },
                Cursor = Cursors.Hand
            };
        }
    }
}
