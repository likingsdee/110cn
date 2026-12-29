// Offline installer adapter. All operations on in-memory copies; the caller owns backups.
using System;
using System.IO;
using System.Xml;
using System.Text;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using System.Security.Cryptography;

internal static class VoiceStage
{
    private static byte[] Embedded(string name)
    {
        using (var s = typeof(VoiceStage).Assembly.GetManifestResourceStream(name))
        using (var buf = new MemoryStream())
        {
            if (s == null) throw new InvalidDataException("声音资源缺失 " + name);
            s.CopyTo(buf);
            return buf.ToArray();
        }
    }

    private static XmlDocument Parse(string text, string expected)
    {
        var doc = new XmlDocument();
        doc.XmlResolver = null;
        var opt = new XmlReaderSettings { DtdProcessing=DtdProcessing.Prohibit, XmlResolver=null };
        using (var reader = XmlReader.Create(new StringReader(text), opt)) doc.Load(reader);
        if (doc.DocumentElement.Name != expected) throw new InvalidDataException("声音清单格式不符");
        return doc;
    }

    // Latin-1 is a reversible byte view. XML insertions use only ASCII.
    // Do not serialize the user's XML or change its original encoding and whitespace.
    internal static byte[] Patch(byte[] before)
    {
        var codec = Encoding.GetEncoding(28591);
        var bom = before.Length >= 3 && before[0]==239 && before[1]==187 && before[2]==191 ? 3 : 0;
        var input = codec.GetString(before, bom, before.Length-bom);
        var existing = Parse(input, "AudioTagDatabase");
        var rules = Parse(Encoding.ASCII.GetString(Embedded("voices")), "Stage");
        var tags = new Dictionary<string,XmlElement>(StringComparer.OrdinalIgnoreCase);
        foreach (XmlNode node in existing.DocumentElement.ChildNodes)
        {
            var e=node as XmlElement;
            if(e==null) continue;
            if(e.HasAttribute("ID")) tags[e.GetAttribute("ID")]=e;
            if(e.Name=="RANDOMGROUP")
                foreach(XmlElement sub in e.SelectNodes("PLAYTAG")) tags[sub.GetAttribute("ID")]=sub;
        }
        var redirects = new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
        foreach (XmlElement e in rules.SelectNodes("/Stage/Alias"))
        {
            string id=e.GetAttribute("ID");
            if (!id.StartsWith("WZ_PRECENCIA_",StringComparison.Ordinal))
                throw new InvalidDataException("声音事件越界 " + id);
            if (tags.ContainsKey(id) && tags[id].Name=="VOICE")
                redirects.Add(id, e.GetAttribute("FILE"));
        }
        // Existing leaf events keep their ID, probability and subgroup. Only
        // the file used by an old Precencia request changes.
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        string output = Regex.Replace(input, @"<!--[\s\S]*?-->|<VOICE\s+[^>]*>", delegate(Match m) {
            if (m.Value.StartsWith("<!--",StringComparison.Ordinal)) return m.Value;
            string key=Regex.Match(m.Value,@"\bID\s*=\s*[""']([^""']+)[""']").Groups[1].Value;
            string file;
            if (!redirects.TryGetValue(key,out file)) return m.Value;
            seen.Add(key);
            return Regex.Replace(m.Value,@"\bFILE\s*=\s*[""'][^""']*[""']",delegate(Match s) {
                return "FILE=\""+file+"\"";
            });
        });
        if (seen.Count!=redirects.Count) throw new InvalidDataException("旧化身语音异常");
        var append = new StringBuilder();
        foreach (XmlElement item in rules.SelectNodes("/Stage/Add/*"))
        {
            int total=0,found=0;
            foreach (XmlElement e in item.SelectNodes("self::*[@ID] | PLAYTAG"))
            {
                ++total;
                string id=e.GetAttribute("ID");
                XmlElement prior;
                if (tags.TryGetValue(id,out prior))
                {
                    if (prior.Name!=e.Name || !String.Equals(prior.GetAttribute("FILE"),e.GetAttribute("FILE"),
                            StringComparison.OrdinalIgnoreCase))
                        throw new InvalidDataException("声音标签冲突 " + id);
                    ++found;
                }
            }
            if (total==0 || (found>0 && found!=total)) throw new InvalidDataException("声音分组不完整");
            if (found==0) append.Append('\t').Append(item.OuterXml).Append("\r\n");
        }
        int end=output.LastIndexOf("</AudioTagDatabase>",StringComparison.Ordinal);
        if (end<0) throw new InvalidDataException("audio.xml 不完整");
        if (append.Length>0) output=output.Insert(end,append.ToString());
        var check=Parse(output, "AudioTagDatabase");
        foreach(XmlElement e in check.SelectNodes("/AudioTagDatabase/VOICE"))
        {
            string dest;
            if (redirects.TryGetValue(e.GetAttribute("ID"),out dest) && e.GetAttribute("FILE")!=dest)
                throw new InvalidDataException("语音重定向失败");
        }
        return codec.GetBytes(codec.GetString(before,0,bom)+output);
    }

    private static string Name(byte[] buf, int slot)
    {
        return Convert.ToBase64String(buf,28+264*slot,256);
    }

    private static HashSet<string> Index(byte[] buf)
    {
        if (buf.Length<52 || Encoding.ASCII.GetString(buf,0,16)!="NeoplePack_Bill\0")
            throw new InvalidDataException("声音包格式不符");
        int count=BitConverter.ToInt32(buf,16);
        if (count<1 || count>(buf.Length-52)/264) throw new InvalidDataException("声音包目录异常");
        var keys=new HashSet<string>(StringComparer.Ordinal);
        for(int i=0;i<count;++i)
        {
            int p=20+264*i, start=BitConverter.ToInt32(buf,p), length=BitConverter.ToInt32(buf,p+4);
            if (start<52+264*count || length<4 || start>buf.Length-length ||
                Encoding.ASCII.GetString(buf,start,4)!="OggS" || !keys.Add(Name(buf,i)))
                throw new InvalidDataException("声音包有重复、缺失或未知条目");
        }
        return keys;
    }

    internal static byte[] Pack(byte[] before, bool effect)
    {
        string name=effect ? "effect" : "voice";
        byte[] donor=Embedded(name);
        var rule=Parse(Encoding.ASCII.GetString(Embedded("voices")), "Stage").SelectSingleNode("/Stage/"+name);
        using (var hash=SHA256.Create())
        {
            if (BitConverter.ToString(hash.ComputeHash(donor)).Replace("-","")!=rule.Attributes["sha256"].Value)
                throw new InvalidDataException("内置声音包校验失败");
        }
        // Keep every original NPK byte if all records already exist. Otherwise
        // require a strict superset from the same official bank. Never discard
        // a unique local entry, manufacture a directory or alter its checksum.
        var old=Index(before);
        var available=Index(donor);
        foreach (string s in rule.InnerText.Split(','))
        {
            if (old.Contains(Name(donor, Int32.Parse(s)))) continue;
            if (!old.IsSubsetOf(available)) throw new InvalidDataException("现有声音包含晚期版本不具备的音频，已停止覆盖 " + name);
            return donor;
        }
        return before;
    }
}
