using System.Xml;

namespace PokeDesk.Bluetooth;

// 名片的显示内容永远不能改变发送目的地。联系人查询使用独立的 PBAP 会话。
internal sealed record ContactCard(string Name, string Photo = "")
{
    public static string CleanName(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return "";
        var name=Regex.Replace(value,@"[\p{Cc}\u200e\u200f\u202a-\u202e\u2066-\u2069]","").Trim();
        if (name.Length>120 || Target.IsMatch(name) || Regex.IsMatch(name,@"^[\d()\s\.+-]+$")) return "";
        return name;
    }
}

internal record DirectoryEntry(string Name,string Number,[property:System.Text.Json.Serialization.JsonIgnore]string Photo="",
    [property:System.Text.Json.Serialization.JsonIgnore]int Card=0);

internal static class PhoneBook
{
    private const int MaxHits=4;
    public static byte[] NumberFilter(string number)
    {
        byte[] digits=Encoding.UTF8.GetBytes(number+"\0");
        // SearchProperty=Number, SearchValue 以 NUL 结尾。不给设备发送空查询。
        if(Address.Phone(number)!=number) throw new ArgumentException("号码不匹配。");
        return Bytes.App([0x03,1,1,0x02,checked((byte)digits.Length),..digits,0x04,2,0,MaxHits]);
    }
    public static string[] Handles(byte[] xml)
    {
        if (xml.Length==0) return [];
        using var data=new MemoryStream(xml);
        using var reader=XmlReader.Create(data,new XmlReaderSettings{
            DtdProcessing=DtdProcessing.Ignore,XmlResolver=null,MaxCharactersInDocument=128*1024,
            MaxCharactersFromEntities=256,IgnoreComments=true
        });
        var cards=new HashSet<string>();
        while(reader.Read())
        {
            if(reader.NodeType!=XmlNodeType.Element || reader.LocalName!="card")continue;
            var handle=reader.GetAttribute("handle");
            if(handle!=null && Regex.IsMatch(handle,@"^[0-9a-fA-F]{1,16}\.vcf$") && handle!="0.vcf")
                cards.Add(handle);
            if(cards.Count>MaxHits) return [];
        }
        return cards.ToArray();
    }

    private static string Decode(string text,string header)
    {
        if(header.Contains("QUOTED-PRINTABLE",StringComparison.OrdinalIgnoreCase))
        {
            using var stream=new MemoryStream();
            var raw=Encoding.UTF8.GetBytes(text);
            for(int i=0;i<raw.Length;i++)
            {
                if(raw[i]=='=' && i+2<raw.Length && byte.TryParse(Encoding.ASCII.GetString(raw,i+1,2),
                    NumberStyles.AllowHexSpecifier,CultureInfo.InvariantCulture,out byte value))
                { stream.WriteByte(value);i+=2; }
                else stream.WriteByte(raw[i]);
            }
            text=Encoding.UTF8.GetString(stream.ToArray());
        }
        return text.Contains('\\')?Regex.Replace(text,@"\\([,;\\nN])",m=>m.Groups[1].Value is "n" or "N" ? " " : m.Groups[1].Value):text;
    }
    private static string Photo(string encoded)
    {
        if (encoded.Length is <20 or >2048000) return "";
        try
        {
            byte[] bytes=Convert.FromBase64String(encoded);
            bool jpeg=bytes.AsSpan().StartsWith(new byte[]{255,216,255});
            bool png=bytes.AsSpan().StartsWith(new byte[]{137,80,78,71,13,10,26,10});
            if(!jpeg&&!png) return "";
            return "data:image/"+(jpeg?"jpeg":"png")+";base64,"+Convert.ToBase64String(bytes);
        }
        catch (FormatException) { return ""; }
    }
    private static ContactCard? ParseFields(string vcard,string? expected,List<string>? addresses)
    {
        if(vcard.Length==0||vcard.Length>2500000)return null;
        string text=vcard.TrimStart('\uFEFF').Trim('\r','\n','\0').ReplaceLineEndings("\n");
        if(!text.StartsWith("BEGIN:VCARD\n",StringComparison.OrdinalIgnoreCase)
            ||text.IndexOf("BEGIN:VCARD",1,StringComparison.OrdinalIgnoreCase)>=0
            ||text.IndexOf("END:VCARD",StringComparison.OrdinalIgnoreCase)!=text.Length-"END:VCARD".Length
            ||!text.EndsWith("\nEND:VCARD",StringComparison.OrdinalIgnoreCase)) return null;
        var lines=new List<string>();
        var line=new StringBuilder();
        bool quoted=false;
        foreach (var raw in text.Split('\n'))
        {
            if(quoted && line.Length>0 && line[^1]=='=') {line.Length--;line.Append(raw.TrimStart());}
            else if(raw.StartsWith(' ')||raw.StartsWith('\t'))line.Append(raw.AsSpan(1));
            else
            {
                if(line.Length>0) lines.Add(line.ToString());
                line.Clear().Append(raw);
                quoted=raw.Contains("QUOTED-PRINTABLE",StringComparison.OrdinalIgnoreCase);
            }
        }
        string formatted="",structured="",image="";
        bool match=false;
        foreach(var field in lines)
        {
            int split=field.IndexOf(':');
            if(split<=0)continue;
            string header=field[..split],value=field[(split+1)..];
            int suffix=header.IndexOf(';');
            string key=suffix<0?header:header[..suffix];
            key=key[(key.LastIndexOf('.')+1)..].ToUpperInvariant();
            if(key=="PHOTO") { image=Photo(value);continue; }
            if(value.Length>1500||key is not ("FN" or "N" or "TEL" or "EMAIL"))continue;
            string decoded=Decode(value,header).Trim();
            switch(key)
            {
                case "TEL":case "EMAIL":
                    if((key=="TEL"?Address.Phone(decoded):Address.Mailbox(decoded)) is { } address)
                    {
                        addresses?.Add(address);
                        if(expected!=null&&Address.Same(expected,address))match=true;
                    }
                    break;
                case "FN": formatted=ContactCard.CleanName(decoded);break;
                case "N":
                    var parts=decoded.Split(';');
                    string family=parts[0],given=parts.ElementAtOrDefault(1)??"";
                    structured=ContactCard.CleanName(Regex.IsMatch(family+given,@"[\p{IsCJKUnifiedIdeographs}\p{IsHiragana}\p{IsHangulSyllables}]")
                        ? family+given : (given+" "+family).Trim());
                    break;
            }
        }
        return match||expected==null ? new ContactCard(formatted.Length>0?formatted:structured,image) : null;
    }

    public static ContactCard? Parse(byte[] vcard,string expected=Target.Number)=>
        vcard.Length>2500000?null:ParseFields(Encoding.UTF8.GetString(vcard),expected,null);
    internal static List<DirectoryEntry> ParseDirectory(byte[] data)=>ParseDirectory(data,0,out _);
    internal static List<DirectoryEntry> ParseDirectory(byte[] data,int offset,out int count)
    {
        string text=Encoding.UTF8.GetString(data);
        var rows=new List<DirectoryEntry>();
        int pos=0;count=0;
        var numbers=new List<string>();
        while(pos<text.Length)
        {
            int start=text.IndexOf("BEGIN:VCARD",pos,StringComparison.OrdinalIgnoreCase);
            if(start<0)break;
            int end=text.IndexOf("END:VCARD",start,StringComparison.OrdinalIgnoreCase);
            if(end<0)throw new InvalidDataException("通讯录末页不完整。");
            pos=end+9;
            count++;
            numbers.Clear();
            var card=ParseFields(text[start..pos],null,numbers);
            if(card==null)continue;
            foreach(var number in numbers.DistinctBy(Address.Key))rows.Add(new(card.Name,number,card.Photo,offset+count));
        }
        return rows;
    }
    // 先交付可搜索的姓名和号码，再按页读取照片。两次查询之间可能发生重排，按号码及姓名合并。
    public static async Task<DirectoryEntry[]> Directory(string deviceKey,CancellationToken ct,Action<DirectoryEntry[]>? progress=null,bool includePhotos=true)
    {
        var device=(await DeviceCatalog.Find(ct,true)).FirstOrDefault(x=>x.Key==deviceKey&&x.Allowed);
        if(device==null)return [];
        using var radio=new Radio();
        await radio.Open(device,ct,true);
        var found=new List<DirectoryEntry>();
        Dictionary<(string Key,string Name),int>? lookup=null;
        DirectoryEntry[] Rows()=>found.OrderBy(x=>x.Name,StringComparer.CurrentCultureIgnoreCase).ToArray();
        async Task<int> Page(int offset,int size,bool photos)
        {
            // PBAP Filter 第 8 位为 EMAIL，第 7 位为 TEL。
            var args=Bytes.App(6,8,0,0,0,0,0,0,1,photos?(byte)0x8f:(byte)0x87,7,1,1,4,2,(byte)(size>>8),(byte)size,
                5,2,(byte)(offset>>8),(byte)offset);
            var data=await radio.Protocol.Get("telecom/pb.vcf","x-bt/phonebook",args,ct);
            var rows=ParseDirectory(data,offset,out int count);
            if(!photos)found.AddRange(rows);
            else foreach(var row in rows)
            {
                if(row.Photo.Length>0&&lookup!.TryGetValue((Address.Key(row.Number),row.Name),out int index)&&index>=0)
                    found[index]=found[index] with{Photo=row.Photo};
            }
            return count;
        }
        try
        {
            int total=0;
            while(total<65535)
            {
                int count=await Page(total,256,false);
                total+=count;
                if(count<256)break;
            }
            if(found.Count==0)return [];
            if(!includePhotos)return found.ToArray();
            progress?.Invoke(Rows());
            lookup=[];
            for(int i=0;i<found.Count;i++)
            {
                var key=(Address.Key(found[i].Number),found[i].Name);
                if(!lookup.TryAdd(key,i))lookup[key]=-1;
            }
            long last=Environment.TickCount64;
            for(int offset=0;offset<total;)
            {
                int count=await Page(offset,12,true);
                if(count==0)break;
                offset+=count;
                if(progress!=null&&offset<total&&Environment.TickCount64-last>=900)
                {progress(Rows());last=Environment.TickCount64;}
            }
            return Rows();
        }
        finally
        {
            using var stop=new CancellationTokenSource(650);
            try{await radio.Protocol.Disconnect(stop.Token);}catch{}
        }
    }

    private static async Task<ContactCard?> ReadCard(Obex obex,string expected,CancellationToken ct,
        Action<string>? trace,Action<string,string>? nameReady)
    {
        foreach(string number in expected.StartsWith('+')?new[]{expected,expected[1..]}:new[]{expected})
        {
            var listing=await obex.Get("","x-bt/vcard-listing",NumberFilter(number),ct);
            var hits=Handles(listing);
            trace?.Invoke($"filtered-entries={hits.Length}");
            foreach(string handle in hits)
            {
                // 先用不含照片的轻量名片核对完整号码。大图慢或超时时，姓名仍可先显示。
                if(nameReady!=null)
                {
                    var label=Parse(await obex.Get(handle,"x-bt/vcard",Bytes.App(6,8,0,0,0,0,0,0,1,0x87,7,1,1),ct),expected);
                    if(label==null)continue;
                    if(label.Name.Length>0)nameReady(expected,label.Name);
                }
                // 带照片的名片再次核对号码，避免两次读取之间手机重排了名片。
                var data=await obex.Get(handle,"x-bt/vcard",Bytes.App(6,8,0,0,0,0,0,0,1,0x8f,7,1,1),ct);
                var card=Parse(data,expected);
                trace?.Invoke($"target-verified={card!=null} name={card?.Name.Length>0} photo={card?.Photo.Length>0}");
                if(card!=null)return card;
            }
        }
        return null;
    }

    // 一轮只连一次 PBAP，避免给每个陌生短号重新枚举设备和建立连接。
    internal static async Task<Dictionary<string,ContactCard?>> LookupBatch(string deviceKey,
        IEnumerable<string> numbers,CancellationToken ct,Action<string>? trace=null,Action<string,string>? nameReady=null)
    {
        var found=new Dictionary<string,ContactCard?>(StringComparer.Ordinal);
        if(string.IsNullOrEmpty(deviceKey))return found;
        var devices=await DeviceCatalog.Find(ct,true);
        var device=devices.FirstOrDefault(x=>x.Key==deviceKey&&x.Allowed);
        trace?.Invoke($"pbap-count={devices.Count} bound={device!=null}");
        if(device is null)return found;
        using var radio=new Radio();
        try
        {
            await radio.Open(device,ct,true);
            trace?.Invoke("pbap-ready");
            foreach(var number in numbers.Distinct())
            {
                if(ct.IsCancellationRequested)break;
                if(Address.Phone(number)!=number)continue;
                try{found[number]=await ReadCard(radio.Protocol,number,ct,trace,nameReady);}
                catch(ObexException ex) when(ex.Code is 0xc4 or 0xd1){found[number]=null;}
                catch(Exception ex) when(ex is InvalidDataException or XmlException or FormatException){found[number]=null;}
                catch(Exception) when(found.Count>0){break;}
            }
            return found;
        }
        finally
        {
            trace?.Invoke("stage="+radio.Stage);
            if(radio.Stage=="ready")
            {
                using var stop=new CancellationTokenSource(600);
                try{await radio.Protocol.Disconnect(stop.Token);}catch{}
            }
        }
    }
    public static async Task<ContactCard?> Lookup(string deviceKey,CancellationToken ct,Action<string>? trace=null,string expected=Target.Number)
        =>(await LookupBatch(deviceKey,[expected],ct,trace,(_,_)=>trace?.Invoke("pbap-name-verified"))).GetValueOrDefault(expected);

}
