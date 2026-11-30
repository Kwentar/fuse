using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

// Runs on an STA with an off-screen window. Never uses the user's profile or clipboard.
static class WindowsTests {
    static int checks;
    static string root;
    static void Check(bool condition,string label) { if(!condition)throw new Exception(label);checks++; }
    static void Pump(Task task) {var watch=Stopwatch.StartNew();while(!task.IsCompleted){Application.DoEvents();Thread.Sleep(5);if(watch.Elapsed.TotalSeconds>60)throw new Exception("Timed out");}task.GetAwaiter().GetResult();}
    static T Await<T>(Task<T> task){Pump(task);return task.GetAwaiter().GetResult();}
    static object Field(object obj,string name){return obj.GetType().GetField(name,BindingFlags.Instance|BindingFlags.NonPublic).GetValue(obj);}
    static void Set(object obj,string name,object value){obj.GetType().GetField(name,BindingFlags.Instance|BindingFlags.NonPublic).SetValue(obj,value);}
    static object Invoke(object obj,string name,params object[] args){return obj.GetType().GetMethod(name,BindingFlags.Instance|BindingFlags.NonPublic).Invoke(obj,args);}
    static Transfer FileRow(string id,string state,string time){return new Transfer{ID=id,Peer="test-peer",Name="Фото — длинное имя файла.png",Direction="out",State=state,Time=time,Completed="",Size=100,Done=30,Path="",Export="",Error="",Route="direct"};}
    static Dictionary<string,object> MessageRow(int n,string text){return new Dictionary<string,object>{{"message_id",n.ToString()},{"direction",n%2==0?"in":"out"},{"status","delivered"},{"message",new Dictionary<string,object>{{"timestamp",new DateTime(2026,11,30,10,0,0,DateTimeKind.Utc).AddSeconds(n).ToString("o")},{"text",text}}}};}
    [STAThread] static int Main(string[] args){
        Console.OutputEncoding=new System.Text.UTF8Encoding(false);Console.InputEncoding=new System.Text.UTF8Encoding(false);
        if(args.Contains("--echo")){Console.WriteLine(Data.Serializer().Serialize(new Dictionary<string,object>{{"args",args},{"stdin",Console.In.ReadToEnd()}}));return 0;}
        Application.EnableVisualStyles();Application.SetCompatibleTextRenderingDefault(false);int result=0;
        using(var loop=new Form{ShowInTaskbar=false,StartPosition=FormStartPosition.Manual,Location=new Point(-30000,-30000)}){
            loop.Shown+=(s,e)=>loop.BeginInvoke((Action)(()=>{
                try{root=args[0];Directory.CreateDirectory(root);Models();QueuePersistence();ProcessArguments();CardsAndLayout();if(args.Length>1)Integration(args[1]);Console.WriteLine("PASS: "+checks+" Windows checks");}
                catch(Exception failure){Console.Error.WriteLine(failure);result=1;}
                finally{loop.Close();}
            }));Application.Run(loop);
        }return result;
    }
    static void Models(){
        var old=FileRow("old","delivered","2026-11-30T09:00:00Z");
        var newer=FileRow("new","stored","2026-11-29T09:00:00Z");newer.Completed="2026-11-30T10:01:02.123456789Z";
        Check(Display.Latest(new[]{old,newer})[0]==newer,"sort by completion, not enqueue time");
        Check(Display.DateValue(newer.Completed).Year==2026,"Go nanosecond date");
        Check(old.DateLabel.Contains("Старая запись"),"legacy dates labelled");
        Check(Display.DateValue("invalid")==DateTimeOffset.MinValue,"invalid timestamp");
        string[] relays={"/dns4/relay.example/tcp/4001/p2p/EXAMPLE", "/ip4/192.0.2.1/tcp/4001/p2p/EXAMPLE"};
        Check(RelayShare.Parse(RelayShare.Format(relays)).SequenceEqual(relays),"Mac multi-relay format round trip");
        Check(RelayShare.Parse("ordinary\n"+RelayShare.Format(relays)).Length==0,"marker required");
        Check(RelayShare.Parse("Fuse relay v1\n/unsafe value/p2p/x").Length==0,"reject whitespace");
        Check(Display.WebAddress("https://example.com/a?q=1")&&!Display.WebAddress("file:///test")&&!Display.WebAddress("javascript:alert(1)"),"only web URLs launch");
    }
    static void QueuePersistence(){
        string dir=Path.Combine(root,"queue"),source=Path.Combine(root,"original.bin");Directory.CreateDirectory(dir);File.WriteAllBytes(source,new byte[128]);string id,batch;
        using(var q=new WindowsQueue(dir)){
            q.Stage("test-peer",new[]{source},new List<Transfer>());id=q.Items[0].ID;batch=q.Items[0].Batch;
            Check(Guid.Parse(id)!=Guid.Empty,"stable UUID assigned before IPC");
            bool locked=false;try{using(var other=new WindowsQueue(dir)){} }catch(IOException){locked=true;}Check(locked,"one queue owner");
            q.Change(id,x=>{x.Paused=true;x.PendingAction="pause";});
        }
        using(var q=new WindowsQueue(dir)){
            Check(q.Items[0].ID==id&&q.Items[0].Paused&&q.Items[0].PendingAction=="pause","restart preserves intent and ID");
            var core=FileRow(id,"paused","2026-11-30T09:00:00Z");Check(q.Merge(new List<Transfer>{core}).Count==1,"uncertain submission is not duplicated");
            q.Stage("test-peer",new[]{source},new List<Transfer>{core});Check(q.Items[1].Batch==batch,"staged selection joins active batch");
            q.Change(id,x=>{x.Submitted=true;x.Cancelled=true;});q.Change(q.Items[1].ID,x=>x.Cancelled=true);
        }
        using(var q=new WindowsQueue(dir)){
            Check(q.Items[0].Cancelled&&q.Items[0].Submitted,"cancel survives restart");
            var completed=FileRow(id,"delivered","2026-11-30T09:00:00Z");
            var cancelled=q.Items[1].Transfer();q.Stage("test-peer",new[]{source},new List<Transfer>{completed,cancelled});
            Check(q.Items[2].Batch!=batch,"new batch excludes completed previous batch");
            var rows=q.Merge(new List<Transfer>{completed});Check(q.CurrentBatch(rows,"test-peer").Count==1,"current byte totals include only current batch");
            string last=q.Items[2].ID;q.Change(last,x=>{x.Hidden=true;x.Cancelled=true;});Check(!q.Merge(new List<Transfer>()).Any(x=>x.ID==last),"deleted staged card remains hidden");
            Check(File.ReadAllBytes(source).Length==128,"stage pause cancel leave original unchanged");
        }
        string malformed=Path.Combine(root,"malformed");Directory.CreateDirectory(malformed);File.WriteAllText(Path.Combine(malformed,"windows-queue.json"),"{");bool rejected=false;
        try{using(var q=new WindowsQueue(malformed)){} }catch{rejected=true;}Check(rejected,"corrupt queue fails without reset");Check(File.ReadAllText(Path.Combine(malformed,"windows-queue.json"))=="{","corrupt queue preserved");
    }
    static void ProcessArguments(){
        var client=new CoreClient(Path.Combine(root,"profile with spaces"),Application.ExecutablePath);
        string[] sent={"--echo","C:\\folder with space\\","quote\"value","Русский текст","--stdin"};
        string body="строка 1\nhttps://example.com/?a=1&b=2\n\"quote\"";
        var reply=Await(client.Call(body,sent)).Checked()[0];var actual=((System.Collections.IEnumerable)reply["args"]).Cast<object>().Select(x=>x.ToString()).Skip(3).ToArray();
        Check(actual.SequenceEqual(sent),"Windows quoting round trip");Check(Data.Text(reply,"stdin")==body,"UTF-8 multiline stdin round trip");
    }
    static void CardsAndLayout(){
        string png=Path.Combine(root,"preview-source.png");using(var bitmap=new Bitmap(240,140)){using(var g=Graphics.FromImage(bitmap)){g.Clear(Color.DarkOrange);g.FillEllipse(Brushes.White,30,20,100,100);}bitmap.Save(png);}
        using(var thumbnail=Await(Thumbnails.Get(png)))Check(thumbnail!=null&&thumbnail.Width>0,"native Shell image thumbnail");
        var complete=FileRow("file","delivered","2026-11-30T10:00:03Z");complete.Path=png;complete.Completed="2026-11-30T10:01:00Z";
        using(var host=new Form{ShowInTaskbar=false,StartPosition=FormStartPosition.Manual,Location=new Point(-30000,-30000),Size=new Size(780,600)}){
            var card=new FileCard(complete,false,(a,t)=>{});card.Width=680;host.Controls.Add(card);host.Show();Application.DoEvents();
            Check(!card.Progress.Visible&&!card.Details.Text.Contains("/с")&&!card.Details.Text.Contains("100%"),"finished card has no progress noise");
            complete.Path=Path.Combine(root,"missing");card.Update(complete);Check(card.Details.Text.Contains("недоступен"),"missing local file explicit");
            card.Update(FileRow("active","sending","2026-11-30T10:00:00Z"));Check(card.Progress.Visible&&card.Progress.Value==30,"active byte progress");
            string copied=null;var message=new MessageCard(MessageRow(1,"first\nhttps://example.com"),(a,t,id)=>{if(a=="copy")copied=t;});host.Controls.Add(message);message.Top=250;message.Width=680;
            var actions=(FlowLayoutPanel)Field(message,"actions");((Button)actions.Controls[0]).PerformClick();Check(copied==message.MessageText,"copy action uses exact message text");host.Close();
        }
        using(var window=new Messenger(Path.Combine(root,"render-profile"),"",null,false)){
            window.ShowInTaskbar=false;window.StartPosition=FormStartPosition.Manual;window.Location=new Point(-30000,-30000);window.Show();
            Set(window,"peer","test-peer");Set(window,"files",new List<Transfer>{complete});Set(window,"forceBottom",true);
            var rows=Enumerable.Range(0,26).Select(n=>MessageRow(n,"Сообщение "+n+"\nhttps://example.com — длинная строка для проверки переноса текста.")).ToList();
            window.RenderTimeline(rows);Invoke(window,"RenderFiles");Application.DoEvents();var timeline=(CardList)Field(window,"timeline");
            Check(timeline.Controls.OfType<FileCard>().Count()==1,"file shares message timeline");Check(timeline.AtBottom,"opening chat shows last event");
            timeline.AutoScrollPosition=new Point(0,250);Application.DoEvents();int before=timeline.VerticalScroll.Value;window.RenderTimeline(rows);Application.DoEvents();Check(Math.Abs(timeline.VerticalScroll.Value-before)<=3,"poll preserves history reading position");
            window.Size=new Size(850,650);Application.DoEvents();Render(window,"window-narrow.png");
            Check(timeline.Width>300&&timeline.Height>100,"narrow window has useful chat area");
            Check(!timeline.HorizontalScroll.Visible,"no horizontal chat scrollbar at minimum width");
            window.Size=new Size(1240,850);Set(window,"forceBottom",true);window.RenderTimeline(rows);Application.DoEvents();Render(window,"window-normal.png");
            window.Scale(new SizeF(1.25f,1.25f));Application.DoEvents();Render(window,"window-scale125.png");
            Check(timeline.Controls.Cast<Control>().All(c=>c.Width<=timeline.ClientSize.Width),"scaled cards fit viewport");
            window.Scale(new SizeF(1.6f,1.6f));Application.DoEvents();Render(window,"window-scale200.png");
            Check(timeline.Controls.Cast<Control>().All(c=>c.Width<=timeline.ClientSize.Width),"200 percent cards fit viewport");
            var send=(Button)Field(window,"sendButton");var main=(TableLayoutPanel)send.Parent.Parent;
            Check(window.PointToClient(send.PointToScreen(Point.Empty)).Y+send.Height<=window.ClientSize.Height,"compose fits 200 percent viewport: "+window.ClientSize+" main="+main.Bounds+" rows="+String.Join(",",main.GetRowHeights()));
            window.Close();
        }
    }
    static void Render(Form form,string name){using(var image=new Bitmap(form.Width,form.Height)){form.DrawToBitmap(image,new Rectangle(Point.Empty,form.Size));image.Save(Path.Combine(root,name));}}
    static void Integration(string profile){
        var client=new CoreClient(profile,Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"messenger.exe"));
        var deadline=DateTime.UtcNow.AddSeconds(30);CoreReply reply;
        do{reply=Await(client.Call(null,"status"));if(reply.Error=="")break;Thread.Sleep(200);}while(DateTime.UtcNow<deadline);reply.Checked();
        var contacts=Await(client.Call(null,"contacts")).Checked();string peer=Data.Text(contacts[0],"peer_id");
        string message="Windows integration\nhttps://example.com\nТочный UTF-8 текст";
        var sent=Await(client.Call(message,"send",peer,"--stdin")).Checked();string mid=Data.Text(sent[0],"message_id");
        var history=Await(client.Call(null,"history",peer,"--limit","200")).Checked();Check(history.Any(x=>Data.Text(x,"message_id")==mid),"text through secure IPC and loopback peer");
        Await(client.Call(null,"delete-message",mid)).Checked();Check(!Await(client.Call(null,"history",peer,"--limit","200")).Checked().Any(x=>Data.Text(x,"message_id")==mid),"local text deletion");
        string source=Path.Combine(root,"передача с пробелами.bin");var bytes=new byte[131072];new Random(17).NextBytes(bytes);File.WriteAllBytes(source,bytes);string id=Guid.NewGuid().ToString();
        Await(client.Call(null,"--","queue-file",peer,source,id)).Checked();Await(client.Call(null,"--","queue-file",peer,source,id)).Checked();
        Transfer transferred=null;deadline=DateTime.UtcNow.AddSeconds(30);
        do{var files=Await(client.Call(null,"files")).Checked().Select(Transfer.Read).ToList();transferred=files.SingleOrDefault(x=>x.ID==id&&x.Direction=="out");if(transferred!=null&&transferred.Finished)break;Thread.Sleep(100);}while(DateTime.UtcNow<deadline);
        Check(transferred!=null&&transferred.State=="delivered"&&transferred.Completed!="","idempotent queue and completion timestamp");
        string received=Directory.GetFiles(Path.Combine(Path.GetDirectoryName(profile),"other"),"*.bin",SearchOption.AllDirectories).FirstOrDefault();
        // Core stores incoming contents under UUIDs, independent of the displayed extension.
        var candidates=Directory.GetFiles(Path.Combine(Path.GetDirectoryName(profile),"other"),"*",SearchOption.AllDirectories).Where(x=>new FileInfo(x).Length==bytes.Length);
        using(var sha=SHA256.Create()){byte[] expected=sha.ComputeHash(bytes);Check(candidates.Any(x=>sha.ComputeHash(File.ReadAllBytes(x)).SequenceEqual(expected)),"received bytes match SHA-256");}
        Await(client.Call(null,"delete-file",id)).Checked();Check(File.Exists(source),"unchecking delete-local preserves outgoing original");var deleted=Await(client.Call(null,"files")).Checked().Select(Transfer.Read).Single(x=>x.ID==id);Check(deleted.Hidden,"file tombstone retained for deduplication");using(var queue=new WindowsQueue(profile))Check(!queue.Merge(new List<Transfer>{deleted}).Any(x=>x.ID==id),"file card hidden");
        var relays=Await(client.Call(null,"relays")).Checked();string address=Data.Text(relays[0],"address");Await(client.Call(null,"relay-remove",address,"--bootstrap")).Checked();Check(Await(client.Call(null,"relays")).Checked().Count==0,"relay removal persisted");Await(client.Call(null,"relay-add",address,"--bootstrap")).Checked();Check(Await(client.Call(null,"relays")).Checked().Count==1,"relay addition persisted");
        string queuedID;
        using(var window=new Messenger(profile,peer,null,false)){
            window.ShowInTaskbar=false;window.StartPosition=FormStartPosition.Manual;window.Location=new Point(-30000,-30000);window.Show();SynchronizationContext.SetSynchronizationContext(new WindowsFormsSynchronizationContext());Pump((Task)Invoke(window,"StartNode"));Check((bool)Field(window,"initialized"),"GUI attaches to isolated IPC core");
            Pump((Task)Invoke(window,"QueueFiles",(object)new[]{source}));var queue=(WindowsQueue)Field(window,"queueStore");queuedID=queue.Items.Last().ID;
            deadline=DateTime.UtcNow.AddSeconds(30);
            do{Pump((Task)Invoke(window,"Poll"));Application.DoEvents();if(queue.Items.Last().Submitted&&((List<Transfer>)Field(window,"files")).Any(x=>x.ID==queuedID&&x.Finished))break;Thread.Sleep(50);}while(DateTime.UtcNow<deadline);
            Check(queue.Items.Last().Submitted&&((List<Transfer>)Field(window,"files")).Any(x=>x.ID==queuedID&&x.Finished),"GUI staged worker delivers persisted ID");
            queue.Stage(peer,new[]{source},(List<Transfer>)Field(window,"files"));queue.Change(queue.Items.Last().ID,x=>{x.Paused=true;x.PendingAction="pause";});
            Set(window,"exiting",true);window.Close();
        }
        using(var queue=new WindowsQueue(profile)){Check(queue.Items.Any(x=>x.ID==queuedID&&x.Submitted),"GUI shutdown keeps submitted queue");Check(queue.Items.Last().Paused&&!queue.Items.Last().Submitted,"restart leaves staged pause intact");}
    }
}
