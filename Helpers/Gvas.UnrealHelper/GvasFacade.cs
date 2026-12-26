using System;
using Auradite.PluginApi;
using Newtonsoft.Json;

namespace Gvas.UnrealHelper
{
    /// <summary>
    /// Global Unreal Engine GVAS helper exposed to Auradite and TitleId plugins
    /// via C:\Auradite\SaveEditor\Helpers\Gvas.UnrealHelper.dll.
    /// </summary>
    public sealed class GvasFacade : ISaveHelper
    {
        public static readonly Guid GvasHelperId = new Guid("6E5A0001-4756-4153-9A1B-475641534A53");
        public static readonly GvasFacade Instance = new GvasFacade();

        public Guid HelperId => GvasHelperId;
        public string Name => "Gvas.UnrealHelper";
        public string Version => "1.0.0";

        public int FindGvasOffset(byte[] data) => GvasConverter.FindGvasOffset(data);
        public bool IsGvas(byte[] data) => GvasConverter.IsGvas(data);
        public string ToJson(byte[] gvasBytes, Formatting formatting = Formatting.Indented) => GvasConverter.ToJson(gvasBytes, formatting);
        public byte[] FromJson(string json) => GvasConverter.FromJson(json);
    }
}
