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
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    static extern IntPtr SendMessage(IntPtr hwnd,int message,IntPtr wParam,IntPtr lParam);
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
                try{root=args[0];Directory.CreateDirectory(root);Models();QueuePersistence();ProcessArguments();RelayWindows();CardsAndLayout();if(args.Length>1)Integration(args[1]);Console.WriteLine("PASS: "+checks+" Windows checks");}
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
    static IEnumerable<Control> Children(Control rootControl){
        foreach(Control c in rootControl.Controls){yield return c;foreach(var nested in Children(c))yield return nested;}
    }
    static void RelayWindows(){
        using(var install=new RelayProvision(address=>Task.FromResult(0),()=>Task.FromResult(0),address=>Task.FromResult("available"),false)){
            install.ShowInTaskbar=false;install.StartPosition=FormStartPosition.Manual;install.Location=new Point(-30000,-30000);install.Show();Application.DoEvents();
            var connect=(Button)install.AcceptButton;
            Check(!connect.Enabled&&((TextBox)Field(install,"password")).UseSystemPasswordChar,"installer requires an IP and masks SSH passwords");
            ((TextBox)Field(install,"host")).Text="192.0.2.12";
            Check(connect.Enabled&&((TextBox)Field(install,"key")).Text=="","installer supports password or agent without a key path");
            var pos=install.PointToClient(connect.PointToScreen(Point.Empty));
            Check(pos.Y+connect.Height<=install.ClientSize.Height,"install action fits the setup window");
            using(var shot=new Bitmap(install.Width,install.Height)){install.DrawToBitmap(shot,new Rectangle(Point.Empty,shot.Size));shot.Save(Path.Combine(root,"relay-install.png"));}
            ((TextBox)Field(install,"host")).Text="invalid";
            string rejected="";
            try{Await((Task<string>)Invoke(install,"RunInstaller"));}catch(IOException e){rejected=e.Message;}
            Check(rejected.Contains("Проверьте IP"),"GUI can exchange UTF-8 requests and errors with the packaged installer");
        }
        var offline=new CoreClient(Path.Combine(root,"offline-relay-profile"),Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"messenger.exe"));
        var profile=Await(offline.Call(null,"init")).Checked();
        string fixture="/ip4/192.0.2.12/tcp/4001/p2p/"+Data.Text(profile.Single(),"peer_id");
        Await(offline.Call(null,"relay-add",fixture,"--bootstrap")).Checked();
        Check(Data.Text(Await(offline.Call(null,"relays")).Checked().Single(),"address")==fixture,"a first relay can be saved before the node starts");
        Await(offline.Call(null,"relay-remove",fixture,"--bootstrap")).Checked();
        Check(Await(offline.Call(null,"relays")).Checked().Count==0,"offline relay removal persists");
        var names=new RelayNames(root);
        var first=new RelayEndpoint("/dns4/relay.example/tcp/4001/p2p/TEST-SERVER-ONE");
        var second=new RelayEndpoint("/ip4/192.0.2.15/tcp/4001/p2p/TEST-SERVER-TWO");
        names.Save(first,"Основной сервер");
        Check(new RelayNames(root).Describe(first.Address).Title=="Основной сервер","local relay name survives restart");
        var all=new[]{first,second};var saved=all.Select(r=>r.Address).ToArray();
        using(var dialog=new RelayDialog(RelayView.Share,"Анна",all,saved,a=>Task.FromResult(a==first.Address?"reserved":"unreachable"))){
            dialog.StartPosition=FormStartPosition.Manual;dialog.Location=new Point(-30000,-30000);dialog.Show();Application.DoEvents();
            var controls=Children(dialog).ToArray();
            Check(controls.Any(c=>c.Text.Contains("Подключён"))&&controls.Any(c=>c.Text.Contains("Не отвечает")),"relay reservation and failed probe have distinct text");
            Check(!controls.Any(c=>c.Text.Contains("/p2p/"))&&controls.Any(c=>c.Text.Contains("relay.example")),"raw connection strings hidden; hostname visible");
            var buttons=controls.OfType<Button>().ToArray();var send=buttons.Single(b=>b.Text.StartsWith("Отправить"));
            buttons.Single(b=>b.Text=="Снять выбор").PerformClick();Check(!send.Enabled,"no selection disables sending");
            controls.OfType<CheckBox>().Last().Checked=true;Check(send.Enabled&&dialog.SelectedAddresses.SequenceEqual(new[]{second.Address}),"only the chosen original address is shared");
            buttons.Single(b=>b.Text=="Выбрать все").PerformClick();
            foreach(int percent in new[]{100,150,200}){
                if(percent>100)dialog.Scale(new SizeF(percent==150?1.5f:4f/3,percent==150?1.5f:4f/3));
                dialog.PerformLayout();Application.DoEvents();
                var pos=dialog.PointToClient(send.PointToScreen(Point.Empty));
                Check(pos.X>=0&&pos.Y>=0&&pos.X+send.Width<=dialog.ClientSize.Width&&pos.Y+send.Height<=dialog.ClientSize.Height&&
                    send.Width>=TextRenderer.MeasureText(send.Text,send.Font).Width&&send.Height>=send.Font.Height+2,"send action fits "+percent+" percent");
                using(var shot=new Bitmap(dialog.Width,dialog.Height)){dialog.DrawToBitmap(shot,new Rectangle(Point.Empty,shot.Size));shot.Save(Path.Combine(root,"relay-"+percent+".png"));}
            }
        }
        var many=Enumerable.Range(0,15).Select(i=>new RelayEndpoint("/dns4/relay"+i+".example/tcp/4001/p2p/TEST"+i)).ToArray();
        using(var dialog=new RelayDialog(RelayView.Settings,"",many,many.Select(x=>x.Address),a=>Task.FromResult("available"))){
            dialog.StartPosition=FormStartPosition.Manual;dialog.Location=new Point(-30000,-30000);dialog.Show();dialog.Size=dialog.MinimumSize;Application.DoEvents();
            var scroll=Children(dialog).OfType<Panel>().Single(p=>p.AutoScroll);
            Check(scroll.VerticalScroll.Visible&&!scroll.HorizontalScroll.Visible,"long list scrolls vertically even at minimum width");
            var restart=Children(dialog).OfType<Button>().Single(b=>b.Text=="Перезапустить сеть");
            Check(dialog.PointToClient(restart.PointToScreen(Point.Empty)).Y+restart.Height<=dialog.ClientSize.Height,"settings actions stay visible");
        }
        string original=RelayShare.Format(saved);var row=MessageRow(0,original);
        using(var outgoing=new MessageCard(MessageRow(1,original),(verb,body,id)=>{})){
            Check(!Children(outgoing).Any(c=>c.Text=="Добавить relay"),"sender sees no accept action");
        }
        string accepted=null;
        using(var card=new MessageCard(row,(verb,body,id)=>{if(verb=="relay")accepted=body;})){
            var accept=Children(card).OfType<Button>().Single(b=>b.Text=="Добавить relay");
            Check(accepted==null,"opening a relay card does not import it");
            accept.PerformClick();
            Check(accepted==original,"one click passes all invitation addresses");
            card.DescribeRelays(addr=>addr,addr=>true);
            Check(accept.Text=="Добавлено"&&!accept.Enabled,"already applied card disabled");
            card.DescribeRelays(addr=>names.Describe(addr).Title,addr=>false);
            Check(accept.Enabled,"removed relay can be imported again");
            Check(card.MessageText==original&&!Children(card).Any(c=>c.Text.Contains("/p2p/")),"chat displays a summary and preserves complete payload");
        }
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
        string png=Path.Combine(root,"preview-source.png");using(var bitmap=new Bitmap(240,140)){using(var g=Graphics.FromImage(bitmap)){g.Clear(Color.FromArgb(249,214,161));
                using(var sun=new SolidBrush(Color.FromArgb(250,155,76)))g.FillEllipse(sun,154,16,41,41);
                using(var ridge=new SolidBrush(Color.FromArgb(116,143,149)))g.FillPolygon(ridge,new[]{new Point(0,100),new Point(66,32),new Point(127,91),new Point(163,56),new Point(240,115),new Point(240,140),new Point(0,140)});
                using(var ridge=new SolidBrush(Color.FromArgb(50,77,82)))g.FillPolygon(ridge,new[]{new Point(0,69),new Point(84,113),new Point(166,78),new Point(240,122),new Point(240,140),new Point(0,140)});}bitmap.Save(png);}
        using(var thumbnail=Await(Thumbnails.Get(png)))Check(thumbnail!=null&&thumbnail.Width>0,"native Shell image thumbnail");
        var complete=FileRow("file","delivered","2026-11-30T10:00:03Z");complete.Path=png;complete.Completed="2026-11-30T10:01:00Z";
        using(var host=new Form{ShowInTaskbar=false,StartPosition=FormStartPosition.Manual,Location=new Point(-30000,-30000),Size=new Size(780,600)}){
            var card=new FileCard(complete,false,(a,t)=>{});card.Width=680;host.Controls.Add(card);host.Show();Application.DoEvents();
            Check(!card.Progress.Visible&&!card.Details.Text.Contains("/с")&&!card.Details.Text.Contains("100%"),"finished card has no progress noise");
            complete.Path=Path.Combine(root,"missing");card.Update(complete);Pump(Task.Delay(100));card.Update(complete);Pump(Task.Delay(100));Check(card.Details.Text.Contains("недоступен"),"missing local file explicit");
            card.Update(FileRow("active","sending","2026-11-30T10:00:00Z"));Check(card.Progress.Visible&&card.Progress.Value==30,"active byte progress");
            string copied=null;var message=new MessageCard(MessageRow(1,"first\nhttps://example.com"),(a,t,id)=>{if(a=="copy")copied=t;});host.Controls.Add(message);message.Top=250;message.Width=680;
            var actions=(FlowLayoutPanel)Field(message,"actions");((Button)actions.Controls[0]).PerformClick();Check(copied==message.MessageText,"copy action uses exact message text");host.Close();
        }
        string copiedBody="",copiedID="";
        using(var bubble=new PlainBubble((verb,value,id)=>{copiedBody=value;copiedID=id;})){
            var entry=ChatEvent.Message(MessageRow(19,"Текст для копирования"));
            bubble.Bind(entry,410);bubble.AccessibilityObject.DoDefaultAction();
            Check(copiedBody==entry.Body&&copiedID=="19","copy on a recycled bubble uses the actual message ID");
            TextSelection.Begin(bubble,new Rectangle(12,8,230,26),entry.Body,Theme.Sent,new Point(0,0),new Point(80,8));
            Check(bubble.Controls.OfType<RichTextBox>().Single().SelectionLength>0,"partial text selection");
            bubble.Bind(ChatEvent.Message(MessageRow(20,"Следующая строка")),410);
            Check(!bubble.Controls.OfType<RichTextBox>().Any(),"selection editor is removed before recycling");
        }
        using(var window=new Messenger(Path.Combine(root,"render-profile"),"",null,false)){
            window.ShowInTaskbar=false;window.StartPosition=FormStartPosition.Manual;window.Location=new Point(-30000,-30000);window.Show();
            var contacts=(ListBox)Field(window,"contacts");
            foreach(string name in new[]{"Анна Волкова","Михаил Соколов","Лена Морозова"})
                contacts.Items.Add(new Contact{Name=name,ID=contacts.Items.Count==0?"test-peer":name});
            contacts.SelectedIndex=0;
            ((Label)Field(window,"network")).Text="● Сеть готова";((Label)Field(window,"network")).ForeColor=Color.SeaGreen;
            ((TextBox)Field(window,"account")).Text="Мой профиль";Invoke(window,"ShowProfile");
            complete.Path=png;
            var archive=FileRow("pdf","stored","2026-11-29T17:42:00Z");archive.Name="Расписание.pdf";archive.Direction="in";
            Set(window,"files",new List<Transfer>{complete,archive});Set(window,"forceBottom",true);
            var history=Enumerable.Range(0,200).Select(n=>ChatEvent.Message(MessageRow(n,"Сообщение "+n+" с проверкой переноса текста."))).ToList();
            var clock=Stopwatch.StartNew();Invoke(window,"Present",history);Application.DoEvents();
            var timeline=(ConversationView)Field(window,"timeline");
            Console.WriteLine("Open 200 events: "+clock.ElapsedMilliseconds+" ms, "+timeline.LiveCount+" native cards");
            Check(timeline.RowCount==200&&timeline.LiveCount<32,"long history is virtualized");
            Check(timeline.AtBottom,"opening chat shows last event");
            timeline.ScrollTo(0);Application.DoEvents();
            Check(timeline.VisibleCards.OfType<FileCard>().Any(),"file shares message timeline");
            timeline.ScrollTo(250);int before=timeline.Offset;Invoke(window,"Present",history);
            Check(Math.Abs(timeline.Offset-before)<=3,"poll preserves reading position");
            clock.Restart();
            for(int i=0;i<100;i++){timeline.ScrollTo(i*60);Application.DoEvents();}
            Console.WriteLine("100 scroll steps: "+clock.ElapsedMilliseconds+" ms");
            Check(timeline.LiveCount<32,"bounded native rows during scrolling");
            Invoke(window,"Remember","test-peer",history);
            var second=new List<ChatEvent>{ChatEvent.Message(MessageRow(1,"Только второй контакт"))};
            Invoke(window,"Remember","Михаил Соколов",second);
            clock.Restart();contacts.SelectedIndex=1;contacts.SelectedIndex=0;Application.DoEvents();
            Console.WriteLine("Two cached contact switches: "+clock.ElapsedMilliseconds+" ms");
            Check(timeline.RowCount==200&&timeline.AtBottom,"cached conversation shown by selection handler");
            contacts.SelectedIndex=1;Check(timeline.RowCount==1,"contact switch removes previous content");contacts.SelectedIndex=0;
            Set(window,"historyLimit",2000);
            var mixed=Enumerable.Range(0,2000).Select(n=>ChatEvent.Message(MessageRow(n,
                n%4==0?"Подробности на https://example.com/route":"Встречаемся завтра в десять."))).ToList();
            for(int n=20;n<mixed.Count;n+=19){
                var file=FileRow("mixed-"+n,"sending",mixed[n].Stamp);
                mixed[n]=ChatEvent.Attachment(file);
            }
            timeline.ShowRows(mixed,true,true);
            Check(timeline.RowCount==2000&&timeline.LiveCount<32,"2000 mixed events keep bounded live rows");
            var times=new List<double>();timeline.ScrollTo(3000);
            for(int i=0;i<120;i++){
                var tick=Stopwatch.StartNew();
                var target=timeline.VisibleCards.First();
                // Wheel messages start over a real child, not the scrollbar.
                SendMessage(target.Handle,0x20A,new IntPtr(-120<<16),IntPtr.Zero);
                Application.DoEvents();times.Add(tick.Elapsed.TotalMilliseconds);
            }
            Check(timeline.Offset>3200,"wheel over a card scrolls the timeline");
            times.Sort();Console.WriteLine("Mixed 2000 events, 120 wheel ticks: p50={0:0.0} ms p95={1:0.0} ms max={2:0.0} ms",times[60],times[113],times[119]);
            int readOffset=timeline.Offset;
            mixed.Add(ChatEvent.Message(MessageRow(2001,"Получено во время чтения")));
            timeline.ShowRows(mixed,false,false);
            Check(Math.Abs(readOffset-timeline.Offset)<3,"new message preserves reading anchor");
            var fileLibrary=new ConversationView((a,b,c)=>{},(a,b)=>{},c=>{},true);
            window.Controls.Add(fileLibrary);fileLibrary.BringToFront();
            var libraryRows=Enumerable.Range(0,120).Select(i=>ChatEvent.Attachment(FileRow("select-"+i,"paused","2026-11-30T08:00:00Z"))).ToList();
            fileLibrary.ShowRows(libraryRows,false,false);Application.DoEvents();
            var selectedFile=fileLibrary.VisibleCards.OfType<FileCard>().First();selectedFile.Selected.Checked=true;
            string selectedID=selectedFile.Item.ID;
            fileLibrary.ScrollTo(9000);fileLibrary.ScrollTo(0);
            Check(fileLibrary.SelectedFiles.Single().ID==selectedID,"library selection survives virtualization");
            fileLibrary.Dispose();Set(window,"historyLimit",200);
            var previewRows=new List<ChatEvent>{
                ChatEvent.Message(MessageRow(0,"Привет! Как прошла поездка?")),
                ChatEvent.Message(MessageRow(1,"Отлично! Разобрал фотографии. Сейчас пришлю обложку.")),
                ChatEvent.Message(MessageRow(2,"Давай! Посмотрю перед встречей.")),
                ChatEvent.Message(MessageRow(5,"Ещё собрал маршрут на завтра. Встречаемся у вокзала?"))
            };
            complete.Name="Обложка поездки.png";Set(window,"forceBottom",true);
            Set(window,"files",new List<Transfer>{complete});
            Invoke(window,"Present",previewRows);Invoke(window,"RenderFiles");Application.DoEvents();
            window.Size=new Size(850,650);Application.DoEvents();Render(window,"window-narrow.png");
            Check(timeline.Width>300&&timeline.Height>100,"narrow window has useful chat area");
            window.Size=new Size(1160,790);Application.DoEvents();Render(window,"window-normal.png");
            window.Scale(new SizeF(1.25f,1.25f));Application.DoEvents();Render(window,"window-scale125.png");
            window.Scale(new SizeF(1.6f,1.6f));Application.DoEvents();Render(window,"window-scale200.png");
            Check(timeline.VisibleCards.All(c=>c.Width<=timeline.Width),"scaled bubbles fit viewport");
            var send=(Button)Field(window,"sendButton");
            Check(window.PointToClient(send.PointToScreen(Point.Empty)).Y+send.Height<=window.ClientSize.Height,"compose fits 200 percent");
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
            string invited=address.Replace("/ip4/127.0.0.1/","/dns4/localhost/");
            Check(invited!=address,"fixture uses loopback");
            Pump((Task)Invoke(window,"ImportRelays",(object)new[]{address,invited}));
            Pump((Task)Invoke(window,"ImportRelays",(object)new[]{address,invited}));
            Check(Await(client.Call(null,"relays")).Checked().Count(x=>Data.Text(x,"address")==invited)==1,"GUI accepts a bundle in the running node and repeated acceptance is safe");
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
