using System;
using System.IO;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;

// 只读扩展登记。磁盘配置可能属于另一个账号，不能代替实时配对。
static class BrowserProfile
{
    [DataContract]
    sealed class Profile
    {
        [DataMember] public Extensions extensions { get; set; }
    }
    [DataContract]
    sealed class Extensions
    {
        [DataMember] public Dictionary<string, Entry> settings { get; set; }
    }
    [DataContract]
    sealed class Entry
    {
        [DataMember] public int location { get; set; }
        [DataMember] public int state { get; set; }
        [DataMember] public string path { get; set; }
    }

    internal static bool Enabled360(string root = null)
    {
        root ??= Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            @"360ChromeX\Chrome\User Data");
        bool Matches(string folder)
        {
            try
            {
                using var file = File.Open(Path.Combine(folder, "Preferences"), FileMode.Open, FileAccess.Read,
                    FileShare.ReadWrite | FileShare.Delete);
                if (file.Length > 16777216) return false;
                var parser = new DataContractJsonSerializer(typeof(Profile),
                    new DataContractJsonSerializerSettings { UseSimpleDictionaryFormat = true });
                var profile = (Profile)parser.ReadObject(file);
                return profile?.extensions?.settings?.Values.Any(e => e?.location == 4 && e.state == 1 &&
                    string.Equals(e.path, Browsers.Folder, StringComparison.OrdinalIgnoreCase)) == true;
            }
            catch (Exception) { return false; } // 读不到或正在写入时不推断安装状态。
        }
        try
        {
            foreach (var folder in new[] { Path.Combine(root, "Default") }.Concat(Directory.EnumerateDirectories(root, "Profile *")))
            {
                if (!Directory.Exists(folder)) continue;
                if (Matches(folder) || Directory.EnumerateDirectories(folder, "360UID*").Any(Matches)) return true;
            }
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        return false;
    }
}
