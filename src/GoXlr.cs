using System;
using System.Collections.Generic;
using System.Linq;

namespace OBShadow
{
    // device ids for each goxlr channel, null for any this goxlr doesn't have
    public sealed class GoXlrDevices
    {
        public string GameId { get; set; }
        public string ChatId { get; set; }
        public string MusicId { get; set; }
        public string SystemId { get; set; }
        public string SampleId { get; set; }
        public string ChatMicId { get; set; }
    }

    // a goxlr shows up as one windows output per channel, so default desktop audio only ever hears one of them
    public static class GoXlr
    {
        private const string Marker = "GoXLR";

        // null when there's no goxlr, or none of its main channels could be told apart
        public static GoXlrDevices Find()
        {
            List<AudioDevice> outputs = AudioDevices.Outputs().Where(IsGoXlr).ToList();
            if (outputs.Count == 0)
            {
                return null;
            }
            List<AudioDevice> inputs = AudioDevices.Microphones().Where(IsGoXlr).ToList();
            var found = new GoXlrDevices
            {
                GameId = Channel(outputs, "Game"),
                ChatId = Channel(outputs, "Chat"),
                MusicId = Channel(outputs, "Music"),
                SystemId = Channel(outputs, "System"),
                SampleId = Channel(outputs, "Sample"),
                ChatMicId = Channel(inputs, "Chat Mic"),
            };
            bool any = found.GameId != null || found.ChatId != null || found.MusicId != null || found.SystemId != null;
            return any ? found : null;
        }

        public static string Id(GoXlrDevices goxlr, string channel)
        {
            switch (channel)
            {
                case "Game": return goxlr.GameId;
                case "Chat": return goxlr.ChatId;
                case "Music": return goxlr.MusicId;
                case "System": return goxlr.SystemId;
                case "Sample": return goxlr.SampleId;
                default: return null;
            }
        }

        public static bool IsGoXlr(AudioDevice device)
        {
            return Mentions(device.Adapter) || Mentions(device.Name);
        }

        private static bool Mentions(string text)
        {
            return text != null && text.IndexOf(Marker, StringComparison.OrdinalIgnoreCase) >= 0;
        }

        // the endpoint name is the channel, the friendly name is "Game (TC-HELICON GoXLR)" if that's missing
        private static string Channel(List<AudioDevice> devices, string channel)
        {
            AudioDevice match = devices.FirstOrDefault(d => string.Equals(d.Endpoint, channel, StringComparison.OrdinalIgnoreCase))
                ?? devices.FirstOrDefault(d => d.Name != null && d.Name.StartsWith(channel + " (", StringComparison.OrdinalIgnoreCase));
            return match?.Id;
        }
    }
}
