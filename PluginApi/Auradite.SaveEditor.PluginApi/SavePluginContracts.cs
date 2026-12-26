using System;
using System.IO;
using System.Threading.Tasks;

namespace Auradite.PluginApi
{
    /// <summary>
    /// Controls how Auradite displays the decoded payload in the Save Editor text pane.
    /// </summary>
    public enum PluginDisplayMode
    {
        Text = 0,
        Json = 1,
        Xml = 2,
        RawBinary = 3
    }

    /// <summary>
    /// Controls how Auradite presents a plugin's custom UI.
    /// </summary>
    public enum PluginUiMode
    {
        /// <summary>No custom UI; plugin only decodes/encodes payloads for Auradite's standard editor.</summary>
        None = 0,
        /// <summary>Small embedded overlay inside the right-hand editor panel (610x254).</summary>
        Embedded = 1,
        /// <summary>Separate standalone window of any size controlled by the plugin.</summary>
        StandaloneWindow = 2,
        /// <summary>Plugin takes over save management; hides Auradite's save list and Backup/Restore/Export/Import/Delete All buttons.</summary>
        FullTakeover = 3
    }

    /// <summary>
    /// Controls when a plugin's custom UI is launched.
    /// </summary>
    public enum PluginUiTrigger
    {
        OnMatchingBlob = 0,
        OnAnyBlob = 1,
        OnGameLoad = 2
    }

    /// <summary>
    /// Presentation and save-management options declared by a plugin.
    /// </summary>
    public sealed class PluginUiOptions
    {
        public PluginUiMode Mode { get; set; }
        public PluginUiTrigger Trigger { get; set; }
        public bool HandlesSaveManagement { get; set; }
    }

    /// <summary>
    /// Marks a public plugin entry class discovered by Auradite via interface type scanning.
    /// </summary>
    [AttributeUsage(AttributeTargets.Class, Inherited = false, AllowMultiple = false)]
    public sealed class SavePluginAttribute : Attribute
    {
    }

    /// <summary>
    /// Context describing the currently opened save blob passed to a TitleId plugin.
    /// </summary>
    public sealed class SaveContext
    {
        public string TitleIdHex { get; set; }
        public string TitleIdDecimal { get; set; }
        public string GameName { get; set; }
        public string ContainerName { get; set; }
        public string BlobName { get; set; }
        public string UserXuid { get; set; }
        public byte[] RawData { get; set; }
        public MemoryStream RawStream { get; set; }

        public MemoryStream OpenRawMemoryStream()
        {
            if (RawData != null)
                return new MemoryStream(RawData, writable: false);

            if (RawStream != null)
            {
                if (RawStream.CanSeek)
                    RawStream.Position = 0;
                return RawStream;
            }

            return new MemoryStream(0);
        }
    }

    /// <summary>
    /// Result returned by <see cref="ISavePlugin.Decode"/>.
    /// </summary>
    public sealed class PluginDecodeResult
    {
        public bool Handled { get; set; }
        public PluginDisplayMode DisplayMode { get; set; }
        public string DisplayText { get; set; }
        public byte[] DecodedBytes { get; set; }
        public MemoryStream DecodedStream { get; set; }
        public string FormatLabel { get; set; }
        public string StatusMessage { get; set; }
        public object State { get; set; }

        public static PluginDecodeResult NotHandled()
        {
            return new PluginDecodeResult { Handled = false };
        }

        public static PluginDecodeResult OkText(
            string displayText,
            byte[] decodedBytes = null,
            string formatLabel = null,
            string statusMessage = null,
            object state = null)
        {
            return new PluginDecodeResult
            {
                Handled = true,
                DisplayMode = PluginDisplayMode.Text,
                DisplayText = displayText,
                DecodedBytes = decodedBytes,
                FormatLabel = formatLabel,
                StatusMessage = statusMessage,
                State = state
            };
        }

        public static PluginDecodeResult OkJson(
            string jsonText,
            byte[] decodedBytes = null,
            string formatLabel = null,
            string statusMessage = null,
            object state = null)
        {
            return new PluginDecodeResult
            {
                Handled = true,
                DisplayMode = PluginDisplayMode.Json,
                DisplayText = jsonText,
                DecodedBytes = decodedBytes,
                FormatLabel = formatLabel,
                StatusMessage = statusMessage,
                State = state
            };
        }

        public static PluginDecodeResult OkBinary(
            byte[] decodedBytes,
            string displayText = null,
            string formatLabel = null,
            string statusMessage = null,
            object state = null)
        {
            return new PluginDecodeResult
            {
                Handled = true,
                DisplayMode = PluginDisplayMode.RawBinary,
                DisplayText = displayText,
                DecodedBytes = decodedBytes,
                FormatLabel = formatLabel,
                StatusMessage = statusMessage,
                State = state
            };
        }

        public static PluginDecodeResult OkStream(
            MemoryStream decodedStream,
            string displayText = null,
            PluginDisplayMode displayMode = PluginDisplayMode.RawBinary,
            string formatLabel = null,
            string statusMessage = null,
            object state = null)
        {
            if (decodedStream != null && decodedStream.CanSeek)
                decodedStream.Position = 0;

            return new PluginDecodeResult
            {
                Handled = true,
                DisplayMode = displayMode,
                DisplayText = displayText,
                DecodedStream = decodedStream,
                FormatLabel = formatLabel,
                StatusMessage = statusMessage,
                State = state
            };
        }
    }

    /// <summary>
    /// Result returned by <see cref="ISavePlugin.Encode"/> when saving/applying edits.
    /// </summary>
    public sealed class PluginEncodeResult
    {
        public bool Success { get; set; }
        public byte[] EncodedBytes { get; set; }
        public MemoryStream EncodedStream { get; set; }
        public string ErrorMessage { get; set; }
        public string StatusMessage { get; set; }

        public static PluginEncodeResult Ok(byte[] encodedBytes, string statusMessage = null)
        {
            return new PluginEncodeResult
            {
                Success = true,
                EncodedBytes = encodedBytes,
                StatusMessage = statusMessage
            };
        }

        public static PluginEncodeResult OkStream(MemoryStream encodedStream, string statusMessage = null)
        {
            if (encodedStream != null && encodedStream.CanSeek)
                encodedStream.Position = 0;

            return new PluginEncodeResult
            {
                Success = true,
                EncodedStream = encodedStream,
                StatusMessage = statusMessage
            };
        }

        public static PluginEncodeResult Fail(string errorMessage)
        {
            return new PluginEncodeResult
            {
                Success = false,
                ErrorMessage = errorMessage
            };
        }
    }

    /// <summary>
    /// Contract for global helper modules located in C:\Auradite\SaveEditor\Helpers.
    /// </summary>
    public interface ISaveHelper
    {
        Guid HelperId { get; }
        string Name { get; }
        string Version { get; }
    }

    /// <summary>
    /// Obfuscation-safe host interface implemented by Auradite Save Editor.
    /// Plugins communicate solely through this interface, never through Auradite's internal symbols.
    /// </summary>
    public interface ISaveHost
    {
        string CurrentTitleIdHex { get; }
        string CurrentTitleIdDecimal { get; }
        string CurrentGameName { get; }
        string CurrentUserXuid { get; }
        string PluginsDirectory { get; }
        string HelpersDirectory { get; }
        string HelpersDataDirectory { get; }

        IntPtr PluginUiHostHandle { get; }
        int PluginUiWidth { get; }
        int PluginUiHeight { get; }

        void SetStatus(string message);
        void Log(string message);
        string ListSavesJson();
        byte[] ReadBlob(string containerName, string blobName);
        bool WriteBlob(string containerName, string blobName, byte[] data);
        byte[] ReadSiblingBlob(string blobName);
        bool WriteSiblingBlob(string blobName, byte[] data);
        MemoryStream OpenSiblingBlobStream(string blobName);
        bool WriteSiblingBlobStream(string blobName, MemoryStream data);
        object GetHelper(Guid helperId);
        T GetHelper<T>() where T : class;

        void ShowPluginControl(object controlOrForm);
        bool AttachNativeWindow(IntPtr hwnd);
        void HidePluginUi();
        void CommitEditedBytes(byte[] rawSaveBytes);
        void CommitEditedStream(MemoryStream rawSaveStream);
        void CommitEditedText(string editedText);
        Task<bool> SaveAndUploadAsync(byte[] rawSaveBytes = null);
        Task<bool> SaveAndUploadStreamAsync(MemoryStream rawSaveStream);
    }

    /// <summary>
    /// Optional interface for plugins that want to render their own custom UI inside Save Editor's overlay panel.
    /// </summary>
    public interface ISavePluginUi
    {
        bool HasCustomUi(SaveContext context);
        void ShowCustomUi(SaveContext context, PluginDecodeResult decodeResult);
        void CloseCustomUi();
    }

    /// <summary>
    /// Optional interface for plugins to declare a custom UI presentation mode
    /// (Embedded panel, StandaloneWindow of any size, or FullTakeover hiding Auradite's save list and buttons).
    /// </summary>
    public interface ISavePluginUiMode
    {
        PluginUiOptions GetUiOptions(SaveContext context);
    }

    /// <summary>
    /// Contract for TitleId-scoped Save Editor plugins located in C:\Auradite\SaveEditor\Plugins\{TitleId}\.
    /// </summary>
    public interface ISavePlugin
    {
        void Initialize(ISaveHost host);
        bool CanHandle(SaveContext context);
        PluginDecodeResult Decode(SaveContext context);
        PluginEncodeResult Encode(SaveContext context, string editedText, byte[] editedBytes, object state);
    }
}
