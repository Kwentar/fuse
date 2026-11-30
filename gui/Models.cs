using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

sealed class Contact { public string ID, Name; public override string ToString() { return Name; } }

sealed class Transfer {
    public string ID, Peer, Name, Direction, State, Path, Export, Error, Route, Time, Completed;
    public long Size, Done;
    public double Speed;
    public bool Staged, Hidden;
    public string Key { get { return Direction + ":" + Peer + ":" + ID; } }
    public bool Finished { get { return State == "stored" || State == "delivered"; } }
    public bool Terminal { get { return Finished || State == "cancelled"; } }
    public string EventTime { get { return String.IsNullOrEmpty(Completed) ? Time : Completed; } }
    public string LocalPath { get { return Finished ? (String.IsNullOrEmpty(Export) ? Path : Export) : ""; } }
    public bool Available { get { return !String.IsNullOrEmpty(LocalPath) && File.Exists(LocalPath); } }
    public string DateLabel { get { return (String.IsNullOrEmpty(Completed) ? (Finished ? "Старая запись · добавлено " : "Добавлено ") : (Direction == "in" ? "Получено " : "Доставлено ")) + Display.Date(EventTime); } }
    public static Transfer Read(Dictionary<string, object> r) {
        return new Transfer { ID=Data.Text(r,"file_id"), Peer=Data.Text(r,"peer_id"), Name=Data.Text(r,"name"),
            Direction=Data.Text(r,"direction"), State=Data.Text(r,"status"), Path=Data.Text(r,"path"),
            Export=Data.Text(r,"export_path"), Error=String.Join(" · ",new[]{Data.Text(r,"error"),Data.Text(r,"export_error")}.Where(x=>x!="")),
            Route=Data.Text(r,"route"), Time=Data.Text(r,"time"), Completed=Data.Text(r,"completed_at"),
            Size=Data.Number(r,"size"), Done=Math.Max(Data.Number(r,"progress"),Data.Number(r,"transferred")), Speed=Data.Real(r,"bytes_per_second"), Hidden=String.Equals(Data.Text(r,"hidden"),"true",StringComparison.OrdinalIgnoreCase) };
    }
}

static class Data {
    public static string Text(Dictionary<string,object> r,string key) { object v; return r.TryGetValue(key,out v)&&v!=null?v.ToString():""; }
    public static long Number(Dictionary<string,object> r,string key) { long n; return Int64.TryParse(Text(r,key),out n)?n:0; }
    public static double Real(Dictionary<string,object> r,string key) { double n; return Double.TryParse(Text(r,key),out n)?n:0; }
    public static JavaScriptSerializer Serializer() { return new JavaScriptSerializer { MaxJsonLength=16*1024*1024 }; }
}

static class Display {
    public static DateTimeOffset DateValue(string raw) {
        DateTimeOffset value;
        // Go RFC3339Nano can contain nine fractional digits; .NET accepts seven.
        raw=Regex.Replace(raw??"", @"(\.\d{7})\d+", "$1");
        return DateTimeOffset.TryParse(raw,CultureInfo.InvariantCulture,DateTimeStyles.AssumeUniversal,out value)?value:DateTimeOffset.MinValue;
    }
    public static string Date(string raw) { var d=DateValue(raw); return d==DateTimeOffset.MinValue?"время неизвестно":d.ToLocalTime().ToString("dd.MM.yyyy HH:mm"); }
    public static string Bytes(double n) { string[] units={"Б","КБ","МБ","ГБ","ТБ"}; int i=0; while(n>=1000&&i<4){n/=1000;i++;}return n.ToString(i==0?"0":"0.#")+" "+units[i]; }
    public static List<Transfer> Latest(IEnumerable<Transfer> rows) { return rows.OrderByDescending(r=>DateValue(r.EventTime)).ThenByDescending(r=>r.Key,StringComparer.Ordinal).ToList(); }
    public static string State(string state) {
        switch(state) {
            case "waiting":case "queued":return "В очереди"; case "preparing":return "Подготовка / SHA-256";
            case "connecting":return "Подключение"; case "sending":return "Отправляется"; case "receiving":return "Получается";
            case "reconnecting":return "Переподключение"; case "paused":return "На паузе"; case "delivered":return "Доставлено";
            case "stored":return "Получено"; case "cancelled":return "Отменено"; case "delivery_unknown":return "Нет подтверждения";
            case "error":return "Требует внимания"; default:return state;
        }
    }
    public static string Route(string route,string stage) {
        switch(stage){case "trying_lan":return "Ищем в локальной сети";case "negotiating":return "Согласуем соединение";
            case "trying_direct":return "Проверяем прямой канал";case "trying_relay":return "Подключаем relay";case "unreachable":case "disconnected":return "Нет соединения";}
        switch(route){case "lan":return "Локальная сеть";case "direct":return "Напрямую";case "relay":return "Через relay";default:return "—";}
    }
    public static bool WebAddress(string raw) { Uri uri; return Uri.TryCreate(raw,UriKind.Absolute,out uri)&&(uri.Scheme=="https"||uri.Scheme=="http")&&!String.IsNullOrEmpty(uri.Host); }
}

static class RelayShare {
    public const string Marker="Fuse relay v1";
    const string Footer="Это публичные адреса подключения, без SSH-паролей и приватных ключей.";
    public static string[] Parse(string text) {
        var lines=text.Replace("\r","").Split('\n').Select(x=>x.Trim()).ToArray();
        if(lines.Length==0||lines[0]!=Marker)return new string[0];
        var addresses=lines.Skip(1).TakeWhile(x=>x.StartsWith("/")).Distinct().ToArray();
        return addresses.Any(x=>!x.Contains("/p2p/")||x.Any(Char.IsWhiteSpace))?new string[0]:addresses;
    }
    public static string Format(IEnumerable<string> rows) { return Marker+"\n"+String.Join("\n",rows)+"\n"+Footer; }
    public static string Summary(string message,string[] addresses,Func<string,string> describe) {
        var lines=message.Replace("\r","").Split('\n').Skip(1).SkipWhile(x=>x.Trim().StartsWith("/")&&x.Contains("/p2p/"));
        string note=String.Join("\n",lines.Where(x=>x.Trim()!=Footer)).Trim();
        return (addresses.Length==1?"Сервер для связи":"Серверы для связи")+"\n"+String.Join("\n",addresses.Take(3).Select(describe))+
            (addresses.Length>3?"\nЕщё серверов: "+(addresses.Length-3):"")+(note==""?"":"\n"+note);
    }
}

sealed class CoreReply {
    public List<Dictionary<string,object>> Rows=new List<Dictionary<string,object>>();
    public string Error="";
    public List<Dictionary<string,object>> Checked() { if(Error!="")throw new IOException(Error);return Rows; }
}

sealed class CoreClient {
    public readonly string Profile, Engine;
    public CoreClient(string profile,string engine) { Profile=profile;Engine=engine; }
    public static string Quote(string value) {
        var b=new StringBuilder("\"");int slashes=0;
        foreach(char c in value){if(c=='\\'){slashes++;continue;}if(c=='"'){b.Append('\\',slashes*2+1);b.Append(c);}else{b.Append('\\',slashes);b.Append(c);}slashes=0;}
        b.Append('\\',slashes*2);b.Append('"');return b.ToString();
    }
    public ProcessStartInfo StartInfo(params string[] args) {
        return new ProcessStartInfo(Engine,"--data-dir "+Quote(Profile)+" --json "+String.Join(" ",args.Select(Quote))) {
            UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,RedirectStandardError=true,
            RedirectStandardInput=true,StandardOutputEncoding=Encoding.UTF8,StandardErrorEncoding=Encoding.UTF8 };
    }
    public async Task<CoreReply> Call(string input,params string[] args) {
        using(var process=await Task.Run(()=>Process.Start(StartInfo(args)))) {
            Task<string> output=process.StandardOutput.ReadToEndAsync(), error=process.StandardError.ReadToEndAsync();
            if(input!=null){byte[] bytes=Encoding.UTF8.GetBytes(input);await process.StandardInput.BaseStream.WriteAsync(bytes,0,bytes.Length);}
            process.StandardInput.Close();
            var wait=Task.Run(()=>process.WaitForExit());
            if(await Task.WhenAny(wait,Task.Delay(45000))!=wait){try{process.Kill();}catch(InvalidOperationException){}throw new IOException("IPC_RESULT_UNKNOWN: проверьте историю и очередь перед повтором.");}
            var result=new CoreReply();var text=await output;var diagnostic=await error;
            result.Rows=await Task.Run(()=>{
                var serializer=Data.Serializer();
                return text.Split(new[]{'\r','\n'},StringSplitOptions.RemoveEmptyEntries)
                    .Select(line=>serializer.Deserialize<Dictionary<string,object>>(line)).ToList();
            });
            if(process.ExitCode!=0)result.Error=String.IsNullOrWhiteSpace(diagnostic)?"Ошибка ядра ("+process.ExitCode+")":diagnostic.Trim();
            return result;
        }
    }
}

sealed class StagedFile {
    public string ID, Batch, Peer, Path, Time, Error="", PendingAction="";
    public long Size;
    public bool Paused, Submitted, Cancelled, Hidden;
    public Transfer Transfer() { return new Transfer{ID=ID,Peer=Peer,Name=System.IO.Path.GetFileName(Path),Path=Path,Size=Size,Time=Time,Completed="",Direction="out",State=Cancelled?"cancelled":Paused?"paused":Error!=""?"error":"waiting",Error=Error,Export="",Route="",Staged=true}; }
}

// One owner per profile, shared by all chat windows. Persist UUIDs before IPC.
sealed class WindowsQueue : IDisposable {
    public List<StagedFile> Items;
    readonly string path;
    readonly FileStream lease;
    public WindowsQueue(string profile) {
        path=System.IO.Path.Combine(profile,"windows-queue.json");
        lease=new FileStream(System.IO.Path.Combine(profile,"windows-ui.lock"),FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None);
        try { Items=File.Exists(path)?Data.Serializer().Deserialize<List<StagedFile>>(File.ReadAllText(path)):new List<StagedFile>();if(Items==null)throw new IOException("Повреждена очередь Windows"); }
        catch {lease.Dispose();throw;}
    }
    public void Save() {
        string temp=System.IO.Path.Combine(System.IO.Path.GetDirectoryName(path),".atomic-"+Guid.NewGuid().ToString("N"));
        try {
            byte[] bytes=Encoding.UTF8.GetBytes(Data.Serializer().Serialize(Items));
            using(var f=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None)){f.Write(bytes,0,bytes.Length);f.Flush(true);}
            if(File.Exists(path))File.Replace(temp,path,null);else File.Move(temp,path);
        } finally {if(File.Exists(temp))File.Delete(temp);}
    }
    public void Change(string id,Action<StagedFile> change) {
        var old=Data.Serializer().Serialize(Items);change(Items.First(x=>x.ID==id));
        try{Save();}catch{Items=Data.Serializer().Deserialize<List<StagedFile>>(old);throw;}
    }
    public List<Transfer> Merge(List<Transfer> core) {
        var ids=new HashSet<string>(core.Where(x=>x.Direction=="out").Select(x=>x.ID));
        var hidden=new HashSet<string>(Items.Where(x=>x.Hidden).Select(x=>x.ID));
        return core.Where(x=>!x.Hidden&&(x.Direction!="out"||!hidden.Contains(x.ID))).Concat(Items.Where(x=>!x.Submitted&&!x.Hidden&&!ids.Contains(x.ID)).Select(x=>x.Transfer())).ToList();
    }
    public List<Transfer> CurrentBatch(List<Transfer> rows,string peer) {
        var staged=Items.Where(x=>x.Peer==peer).ToList();
        if(staged.Count==0)return rows.Where(x=>x.Peer==peer&&x.Direction=="out"&&!x.Terminal).ToList();
        string batch=staged.Last().Batch;
        var ids=new HashSet<string>(staged.Where(x=>x.Batch==batch).Select(x=>x.ID));
        return rows.Where(x=>x.Direction=="out"&&x.Peer==peer&&ids.Contains(x.ID)).ToList();
    }
    public void Stage(string peer,IEnumerable<string> paths,List<Transfer> current) {
        current=Merge(current.Where(x=>!x.Staged).ToList());
        var previous=Items.LastOrDefault(x=>x.Peer==peer);
        string batch=previous!=null&&CurrentBatch(current,peer).Any(x=>!x.Terminal)?previous.Batch:Guid.NewGuid().ToString();
        var added=paths.Distinct(StringComparer.OrdinalIgnoreCase).Select(p=>new StagedFile{ID=Guid.NewGuid().ToString(),Batch=batch,Peer=peer,Path=System.IO.Path.GetFullPath(p),Size=new FileInfo(p).Length,Time=DateTime.UtcNow.ToString("o")}).ToList();
        Items.AddRange(added);try{Save();}catch{Items.RemoveAll(x=>added.Contains(x));throw;}
    }
    public void Dispose() {lease.Dispose();}
}
