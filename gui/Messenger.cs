using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;

sealed partial class Messenger : Form {
    readonly string data, initialPeer;
    readonly Messenger owner;
    readonly CoreClient core;
    WindowsQueue queueStore;
    WindowsQueue Queue {get{return owner.queueStore;}}
    Process ownedNode;
    NotifyIcon tray;
    bool initialized,polling,closing,exiting,sending,queueBusy,scanning,forceBottom,changingPeer,restarting;
    string peer="",timelineSignature="",downloadDir="",noticeKind="";
    int historyLimit=200;
    DateTime noticeUntil=DateTime.MaxValue,lastRate=DateTime.UtcNow;
    long lastUp,lastDown;
    List<Transfer> files=new List<Transfer>();
    readonly Dictionary<string,string> drafts=new Dictionary<string,string>();
    readonly Dictionary<string,FileCard> timelineFiles=new Dictionary<string,FileCard>();
    readonly ListBox contacts=new ListBox();
    readonly TextBox input=new TextBox(),account=new TextBox();
    readonly Label identity=Theme.Label(""),network=Theme.Label(""),title=Theme.Label("Выберите контакт"),route=Theme.Label(""),rates=Theme.Label(""),notice=Theme.Label(""),batch=Theme.Label(""),folder=Theme.Label("");
    readonly CardList timeline=new CardList(),recent=new CardList();
    readonly System.Windows.Forms.Timer timer=new System.Windows.Forms.Timer{Interval=1200};
    Button register,sendButton;
    Form filesWindow;
    CardList fullFiles;
    CheckBox allPeers;

    [STAThread] static void Main(string[] args) {
        Application.EnableVisualStyles();Application.SetCompatibleTextRenderingDefault(false);
        string profile=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"P2PMessenger");
        if(args.Length==2&&args[0]=="--data-dir")profile=Path.GetFullPath(args[1]);
        Application.Run(new Messenger(profile,"",null,true));
    }
    internal Messenger(string profile,string selected,Messenger parent,bool autoStart) {
        data=profile;initialPeer=selected;owner=parent==null?this:parent.owner;
        core=parent==null?new CoreClient(profile,Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"messenger.exe")):owner.core;
        Text="Fuse";Font=new Font("Segoe UI",10);ForeColor=Theme.Ink;BackColor=Color.White;AutoScaleMode=AutoScaleMode.Dpi;
        MinimumSize=new Size(850,630);Size=new Size(1240,850);StartPosition=FormStartPosition.CenterScreen;
        var root=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=2,RowCount=1,Margin=new Padding(0)};
        root.RowStyles.Add(new RowStyle(SizeType.Percent,100));
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute,292));root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));Controls.Add(root);
        var side=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=1,RowCount=7,Padding=new Padding(10),BackColor=Color.FromArgb(239,241,245)};
        side.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
        foreach(float height in new[]{44f,38f,34f})side.RowStyles.Add(new RowStyle(SizeType.Absolute,height));
        side.RowStyles.Add(new RowStyle(SizeType.Percent,35));side.RowStyles.Add(new RowStyle(SizeType.Absolute,38));side.RowStyles.Add(new RowStyle(SizeType.Percent,65));side.RowStyles.Add(new RowStyle(SizeType.Absolute,42));root.Controls.Add(side,0,0);
        var brand=Theme.Flow();var logo=Theme.Label("Fuse");logo.Font=new Font("Segoe UI",18,FontStyle.Bold);brand.Controls.Add(logo);brand.Controls.Add(ActionButton("Relay…",ManageRelays));side.Controls.Add(brand,0,0);
        var profileBar=Theme.Flow();account.Text="Мой профиль";account.Width=126;register=ActionButton("Создать ID",Register);profileBar.Controls.Add(account);profileBar.Controls.Add(register);side.Controls.Add(profileBar,0,1);
        identity.AutoSize=false;identity.Dock=DockStyle.Fill;identity.AutoEllipsis=true;identity.Font=new Font("Segoe UI",8);identity.Cursor=Cursors.Hand;identity.Click+=(s,e)=>Safe(()=>{if(identity.Tag!=null){Clipboard.SetText((string)identity.Tag);Notify("Мой ID скопирован");}});side.Controls.Add(identity,0,2);
        contacts.Dock=DockStyle.Fill;contacts.BorderStyle=BorderStyle.None;contacts.DrawMode=DrawMode.OwnerDrawFixed;contacts.ItemHeight=48;contacts.BackColor=side.BackColor;contacts.DrawItem+=DrawContact;side.Controls.Add(contacts,0,3);
        var fileHeading=Theme.Flow();fileHeading.Controls.Add(Theme.Label("Последние файлы"));fileHeading.Controls.Add(ActionButton("Все…",()=>{ShowFiles();return Task.FromResult(0);}));side.Controls.Add(fileHeading,0,4);recent.BackColor=side.BackColor;side.Controls.Add(recent,0,5);
        side.Controls.Add(ActionButton("＋ Контакт",AddContact),0,6);
        var main=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=1,RowCount=8,Padding=new Padding(12)};main.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
        foreach(float height in new[]{38f,32f})main.RowStyles.Add(new RowStyle(SizeType.Absolute,height));main.RowStyles.Add(new RowStyle(SizeType.Percent,100));
        foreach(float height in new[]{34f,88f,70f,32f,34f})main.RowStyles.Add(new RowStyle(SizeType.Absolute,height));root.Controls.Add(main,1,0);
        title.Font=new Font("Segoe UI",17,FontStyle.Bold);title.Dock=DockStyle.Fill;title.AutoSize=false;title.AutoEllipsis=true;main.Controls.Add(title,0,0);
        var connection=Theme.Flow();network.ForeColor=Theme.Muted;connection.Controls.Add(network);route.ForeColor=Theme.Muted;connection.Controls.Add(route);rates.ForeColor=Theme.Muted;connection.Controls.Add(rates);main.Controls.Add(connection,0,1);main.RowStyles[1].SizeType=SizeType.AutoSize;
        main.Controls.Add(timeline,0,2);var queueBar=Theme.Flow();batch.Font=new Font("Segoe UI",9);queueBar.Controls.Add(batch);queueBar.Controls.Add(ActionButton("Пауза пачки",()=>BatchAction("pause")));queueBar.Controls.Add(ActionButton("Продолжить",()=>BatchAction("resume")));queueBar.Controls.Add(ActionButton("Отменить пачку",()=>BatchAction("cancel")));main.Controls.Add(queueBar,0,3);main.RowStyles[3].SizeType=SizeType.AutoSize;
        input.Multiline=true;input.AcceptsReturn=true;input.ScrollBars=ScrollBars.Vertical;input.Dock=DockStyle.Fill;main.Controls.Add(input,0,4);
        var compose=Theme.Flow();compose.Dock=DockStyle.Fill;sendButton=ActionButton("Отправить",()=>SendText(null));sendButton.BackColor=Theme.Accent;sendButton.ForeColor=Color.White;compose.Controls.Add(sendButton);compose.Controls.Add(ActionButton("＋ Файлы",PickFiles));compose.Controls.Add(ActionButton("Папка…",PickFolder));compose.Controls.Add(ActionButton("Поделиться relay…",ShareRelays));compose.Controls.Add(ActionButton("Ранее…",async()=>{historyLimit=Math.Min(2000,historyLimit+200);timelineSignature="";await RefreshChat();}));main.Controls.Add(compose,0,5);main.RowStyles[5].SizeType=SizeType.AutoSize;
        var folderBar=Theme.Flow();folder.AutoSize=false;folder.Width=310;folder.Height=28;folder.AutoEllipsis=true;folder.Font=new Font("Segoe UI",8);folderBar.Controls.Add(folder);folderBar.Controls.Add(ActionButton("Папка приёма…",ChooseDownloadDir));main.Controls.Add(folderBar,0,6);main.RowStyles[6].SizeType=SizeType.AutoSize;notice.Dock=DockStyle.Fill;notice.AutoSize=false;notice.AutoEllipsis=true;main.Controls.Add(notice,0,7);
        var contactMenu=new ContextMenuStrip();contactMenu.Items.Add("Копировать Peer ID",null,(s,e)=>Safe(()=>{var c=contacts.SelectedItem as Contact;if(c!=null){Clipboard.SetText(c.ID);Notify("ID контакта скопирован");}}));contactMenu.Items.Add("Отдельное окно чата",null,(s,e)=>{if(peer!="")new Messenger(data,peer,owner,true).Show();});contacts.ContextMenuStrip=contactMenu;
        contacts.MouseDown+=(s,e)=>{if(e.Button==MouseButtons.Right){int i=contacts.IndexFromPoint(e.Location);if(i>=0)contacts.SelectedIndex=i;}};
        contacts.SelectedIndexChanged+=async(s,e)=>{if(changingPeer)return;if(peer!="")drafts[peer]=input.Text;var c=contacts.SelectedItem as Contact;peer=c==null?"":c.ID;title.Text=c==null?"Выберите контакт":c.Name;Text=c==null?"Fuse":c.Name+" — Fuse";input.Text=drafts.ContainsKey(peer)?drafts[peer]:"";historyLimit=200;timelineSignature="";forceBottom=true;RenderFiles();await Run(RefreshChat);};
        input.KeyDown+=async(s,e)=>{if(e.Control&&e.KeyCode==Keys.Enter){e.SuppressKeyPress=true;await Run(()=>SendText(null));}};
        InstallDrop(this);timer.Tick+=async(s,e)=>await Poll();
        if(autoStart)Shown+=async(s,e)=>{if(File.Exists(Path.Combine(data,"identity.key")))await Run(StartNode);else network.Text="Создайте профиль";};
        if(parent==null&&autoStart){tray=new NotifyIcon{Icon=SystemIcons.Application,Text="Fuse",Visible=true};var menu=new ContextMenuStrip();menu.Items.Add("Открыть",null,(s,e)=>{Show();WindowState=FormWindowState.Normal;Activate();});menu.Items.Add("Выход",null,(s,e)=>ExitApplication());tray.ContextMenuStrip=menu;tray.DoubleClick+=(s,e)=>{Show();WindowState=FormWindowState.Normal;Activate();};}
        FormClosing+=(s,e)=>{if(owner==this&&!exiting&&initialized&&e.CloseReason==CloseReason.UserClosing){e.Cancel=true;Hide();return;}closing=true;timer.Stop();if(filesWindow!=null)filesWindow.Close();if(tray!=null)tray.Dispose();if(owner==this){if(ownedNode!=null&&!ownedNode.HasExited)ownedNode.Kill();if(queueStore!=null)queueStore.Dispose();}};
    }
    Button ActionButton(string text,Func<Task> action){return Theme.Button(text,async()=>await Run(action));}
    async Task Run(Func<Task> action){try{await action();}catch(Exception e){Failure(e.Message);}}
    void Safe(Action action){try{action();}catch(Exception e){Failure(e.Message);}}
    void Notify(string text){noticeKind="info";notice.Text=text;notice.ForeColor=Theme.Muted;noticeUntil=DateTime.UtcNow.AddSeconds(5);}
    void Failure(string text){if(closing)return;noticeKind="error";notice.Text=text;notice.ForeColor=Color.FromArgb(170,43,28);noticeUntil=DateTime.MaxValue;}
    async Task<List<Dictionary<string,object>>> Call(params string[] args){return (await core.Call(null,args)).Checked();}
    void DrawContact(object sender,DrawItemEventArgs e){if(e.Index<0)return;var c=(Contact)contacts.Items[e.Index];bool selected=(e.State&DrawItemState.Selected)!=0;using(var brush=new SolidBrush(selected?Theme.Selected:contacts.BackColor))e.Graphics.FillRectangle(brush,e.Bounds);TextRenderer.DrawText(e.Graphics,c.Name,Font,new Rectangle(e.Bounds.X+8,e.Bounds.Y+10,e.Bounds.Width-16,30),Theme.Ink,TextFormatFlags.EndEllipsis);e.DrawFocusRectangle();}
    void InstallDrop(Control c){c.AllowDrop=true;c.DragEnter+=(s,e)=>e.Effect=e.Data.GetDataPresent(DataFormats.FileDrop)?DragDropEffects.Copy:DragDropEffects.None;c.DragDrop+=async(s,e)=>{if(e.Data.GetDataPresent(DataFormats.FileDrop))await Run(()=>QueueFiles((string[])e.Data.GetData(DataFormats.FileDrop)));};foreach(Control child in c.Controls)InstallDrop(child);}
    protected override bool ProcessCmdKey(ref Message msg,Keys keyData){if(keyData==(Keys.Control|Keys.V)){try{if(Clipboard.ContainsFileDropList()){var ignored=Run(()=>QueueFiles(Clipboard.GetFileDropList().Cast<string>().ToArray()));return true;}}catch(System.Runtime.InteropServices.ExternalException){Failure("Буфер обмена занят другим приложением. Повторите вставку.");return true;}}return base.ProcessCmdKey(ref msg,keyData);}
    async Task Register(){if(String.IsNullOrWhiteSpace(account.Text))throw new IOException("Введите имя профиля");await Call("init");File.WriteAllText(Path.Combine(data,"profile.txt"),account.Text);await StartNode();}
    async Task StartNode(){
        if(!File.Exists(core.Engine))throw new IOException("Рядом с Fuse нужен messenger.exe из той же сборки.");
        string id=Data.Text((await Call("id"))[0],"peer_id");identity.Tag=id;identity.Text="Мой ID: "+id;account.ReadOnly=true;register.Visible=false;
        if(File.Exists(Path.Combine(data,"profile.txt")))account.Text=File.ReadAllText(Path.Combine(data,"profile.txt"));
        if(owner==this&&queueStore==null)queueStore=new WindowsQueue(data);
        bool active=true;try{await Call("status");}catch{active=false;}
        if(!active){if(owner!=this)throw new IOException("Откройте основное окно Fuse");ownedNode=Process.Start(core.StartInfo("--gui","run"));ownedNode.StandardInput.Close();ownedNode.OutputDataReceived+=(s,e)=>{};ownedNode.ErrorDataReceived+=(s,e)=>{};ownedNode.BeginOutputReadLine();ownedNode.BeginErrorReadLine();
            for(int i=0;i<30;i++){await Task.Delay(200);try{await Call("status");active=true;break;}catch{if(ownedNode.HasExited)break;}}}
        if(!active)throw new IOException("Сетевой процесс не запущен. Проверьте профиль и конфигурацию.");
        initialized=true;downloadDir=Data.Text((await Call("download-dir"))[0],"path");
        if(downloadDir==""){string downloads=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),"Downloads");using(var key=Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Explorer\User Shell Folders")){if(key!=null){var value=key.GetValue("{374DE290-123F-4565-9164-39C4925E467B}") as string;if(!String.IsNullOrEmpty(value))downloads=Environment.ExpandEnvironmentVariables(value);}}downloadDir=Path.Combine(downloads,"P2PMessenger");await Call("download-dir",downloadDir);}
        folder.Text="Приём: "+downloadDir;await LoadContacts();timer.Start();await Poll();
    }
    async Task LoadContacts(){string selected=peer==""?initialPeer:peer;var rows=await Call("contacts");changingPeer=true;contacts.Items.Clear();foreach(var r in rows)contacts.Items.Add(new Contact{ID=Data.Text(r,"peer_id"),Name=Data.Text(r,"name")});changingPeer=false;for(int i=0;i<contacts.Items.Count;i++)if(((Contact)contacts.Items[i]).ID==selected){contacts.SelectedIndex=i;return;}if(contacts.Items.Count>0)contacts.SelectedIndex=0;}
    async Task AddContact(){if(!initialized)throw new IOException("Сначала создайте профиль");using(var d=new Form{Text="Новый контакт",ClientSize=new Size(500,190),StartPosition=FormStartPosition.CenterParent,Font=Font}){var name=new TextBox{Left=16,Top=34,Width=465};var id=new TextBox{Left=16,Top=95,Width=465};d.Controls.Add(new Label{Text="Имя",Left=16,Top=12});d.Controls.Add(name);d.Controls.Add(new Label{Text="Peer ID",Left=16,Top=72});d.Controls.Add(id);var ok=new Button{Text="Добавить",DialogResult=DialogResult.OK,Left=330,Top=140,Width=150};d.Controls.Add(ok);d.AcceptButton=ok;if(d.ShowDialog(this)!=DialogResult.OK)return;await Call("add-contact",id.Text.Trim(),name.Text.Trim());peer=id.Text.Trim();await LoadContacts();}}
    bool NeedContact(){if(!initialized){Failure("Сначала создайте профиль");return false;}if(peer==""){Failure("Выберите контакт");return false;}return true;}
    async Task Poll(){if(polling||!initialized||closing||restarting)return;polling=true;try{
        var state=(await Call("status"))[0];bool online=Data.Text(state,"state")=="online";network.Text=online?"● Сеть готова":"● Подключение…";network.ForeColor=online?Color.FromArgb(30,126,72):Theme.Muted;
        object obj;if(state.TryGetValue("routes",out obj)){var routes=obj as Dictionary<string,object>;if(routes!=null&&routes.ContainsKey(peer)){var row=routes[peer] as Dictionary<string,object>;route.Text=Display.Route(Data.Text(row,"route"),Data.Text(row,"stage"));}else route.Text="";}
        if(state.TryGetValue("transfers",out obj)){var totals=obj as Dictionary<string,object>;if(totals!=null){double secs=Math.Max(.1,(DateTime.UtcNow-lastRate).TotalSeconds);long up=Data.Number(totals,"uploaded"),down=Data.Number(totals,"downloaded");rates.Text="↑ "+Display.Bytes(Math.Max(0,up-lastUp)/secs)+"/с  ↓ "+Display.Bytes(Math.Max(0,down-lastDown)/secs)+"/с";lastUp=up;lastDown=down;lastRate=DateTime.UtcNow;}}
        var coreFiles=(await Call("files")).Select(Transfer.Read).ToList();files=Queue==null?coreFiles:Queue.Merge(coreFiles);RenderFiles();await RefreshChat();
        if(owner==this)KickQueue();if(DateTime.UtcNow>noticeUntil&&noticeKind=="info")notice.Text="";
    }catch(Exception e){network.Text="● Нет связи с ядром";network.ForeColor=Theme.Muted;Failure(e.Message);}finally{polling=false;}}
    async Task RefreshChat(){if(!initialized||peer==""||closing)return;string selected=peer;var rows=await Call("history",selected,"--limit",historyLimit.ToString());if(peer!=selected||closing)return;RenderTimeline(rows);}
    internal void RenderTimeline(List<Dictionary<string,object>> rows){
        var events=new List<Tuple<string,string,object>>();foreach(var r in rows){object message;if(r.TryGetValue("message",out message)&&message is Dictionary<string,object>)events.Add(Tuple.Create(Data.Text((Dictionary<string,object>)message,"timestamp"),"m:"+Data.Text(r,"message_id"),(object)r));}
        foreach(var item in files.Where(x=>x.Peer==peer))events.Add(Tuple.Create(item.Time,"f:"+item.Key,(object)item));
        events=events.OrderBy(x=>Display.DateValue(x.Item1)).ThenBy(x=>x.Item2,StringComparer.Ordinal).Reverse().Take(historyLimit).Reverse().ToList();
        string signature=peer+"|"+Data.Serializer().Serialize(rows)+"|"+String.Join("|",events.Select(x=>x.Item2));bool bottom=forceBottom||timeline.AtBottom;
        if(signature!=timelineSignature){int scroll=timeline.VerticalScroll.Value;timeline.SuspendLayout();timeline.ClearCards();timelineFiles.Clear();foreach(var entry in events){var transfer=entry.Item3 as Transfer;Control card;if(transfer!=null){var f=new FileCard(transfer,false,FileAction);f.Selected.Visible=false;timelineFiles[transfer.Key]=f;card=f;}else card=new MessageCard((Dictionary<string,object>)entry.Item3,MessageAction);timeline.Controls.Add(card);InstallDrop(card);}timeline.Fit();timeline.ResumeLayout(true);timelineSignature=signature;if(!bottom)timeline.AutoScrollPosition=new Point(0,scroll);}
        foreach(var item in files){FileCard card;if(timelineFiles.TryGetValue(item.Key,out card))card.Update(item);}
        if(bottom&&IsHandleCreated)BeginInvoke((Action)(()=>{if(!closing){timeline.Fit();timeline.ScrollToEnd();}}));forceBottom=false;
    }
    void SyncCards(CardList list,List<Transfer> items,bool compact){
        string keys=String.Join("|",items.Select(x=>x.Key));if((string)list.Tag!=keys){int scroll=list.VerticalScroll.Value;var selected=new HashSet<string>(list.Controls.OfType<FileCard>().Where(x=>x.Selected.Checked).Select(x=>x.Item.Key));list.SuspendLayout();list.ClearCards();foreach(var item in items){var card=new FileCard(item,compact,FileAction);card.Selected.Checked=selected.Contains(item.Key);list.Controls.Add(card);}list.Tag=keys;list.Fit();list.ResumeLayout(true);list.AutoScrollPosition=new Point(0,scroll);}else{for(int i=0;i<items.Count;i++)((FileCard)list.Controls[i]).Update(items[i]);}
    }
    void RenderFiles(){SyncCards(recent,Display.Latest(files).Take(12).ToList(),true);if(fullFiles!=null&&!fullFiles.IsDisposed)SyncCards(fullFiles,Display.Latest(files.Where(x=>allPeers.Checked||x.Peer==peer)),false);
        var current=Queue==null?new List<Transfer>():Queue.CurrentBatch(files,peer);long size=current.Sum(x=>x.Size),done=current.Sum(x=>x.Finished?x.Size:Math.Max(0,Math.Min(x.Size,x.Done)));batch.Text=current.Count==0?"Нет текущей пачки":("Пачка: "+current.Count+" · "+Display.Bytes(done)+" / "+Display.Bytes(size));}
    void ShowFiles(){if(filesWindow!=null&&!filesWindow.IsDisposed){filesWindow.Activate();return;}filesWindow=new Form{Text="Все файлы — Fuse",Size=new Size(780,740),MinimumSize=new Size(540,440),Font=Font,StartPosition=FormStartPosition.CenterParent};fullFiles=new CardList();var bar=Theme.Flow();allPeers=new CheckBox{Text="Все контакты",Checked=true,AutoSize=true};allPeers.CheckedChanged+=(s,e)=>RenderFiles();bar.Controls.Add(allPeers);bar.Controls.Add(ActionButton("Пауза выбранных",()=>SelectedFilesAction("pause")));bar.Controls.Add(ActionButton("Продолжить",()=>SelectedFilesAction("resume")));bar.Controls.Add(ActionButton("Отменить",()=>SelectedFilesAction("cancel")));filesWindow.Controls.Add(fullFiles);filesWindow.Controls.Add(bar);filesWindow.FormClosed+=(s,e)=>{fullFiles=null;};RenderFiles();filesWindow.Show(this);}
    async Task SendText(string supplied){if(sending||!NeedContact())return;string text=supplied??input.Text;if(String.IsNullOrWhiteSpace(text))return;string target=peer;sending=true;sendButton.Enabled=false;try{var result=await core.Call(text,"send",target,"--stdin");bool recorded=result.Rows.Any(x=>Data.Text(x,"message_id")!="");if(result.Error!=""&&!recorded)throw new IOException("Результат отправки неизвестен. Проверьте историю перед повтором. "+result.Error);if(supplied==null&&peer==target&&input.Text==text)input.Clear();if(supplied==null&&drafts.ContainsKey(target)&&drafts[target]==text)drafts[target]="";if(result.Error!="")Failure("Доставка не подтверждена; используйте повтор из истории.");else Notify("Сообщение отправлено");if(peer==target)forceBottom=true;await RefreshChat();}finally{sending=false;sendButton.Enabled=true;}}
    void MessageAction(string action,string text,string id){var ignored=Run(async()=>{switch(action){case "copy":Clipboard.SetText(text);Notify("Текст скопирован");break;case "link":if(Display.WebAddress(text))Process.Start(new ProcessStartInfo(text){UseShellExecute=true});break;case "relay":await ImportRelays(RelayShare.Parse(text));break;case "retry":await Call("retry",id);await RefreshChat();break;case "delete":if(MessageBox.Show(this,"Удалить сообщение только на этом устройстве? У собеседника оно останется.","Удаление",MessageBoxButtons.OKCancel)!=DialogResult.OK)return;await Call("delete-message",id);await RefreshChat();break;}});}
    async Task ChooseDownloadDir(){if(!initialized)return;using(var dialog=new FolderBrowserDialog{Description="Папка автоматического сохранения входящих",SelectedPath=downloadDir})if(dialog.ShowDialog(this)==DialogResult.OK){await Call("download-dir",dialog.SelectedPath);downloadDir=dialog.SelectedPath;folder.Text="Приём: "+downloadDir;}}
    void ExitApplication(){if(files.Any(x=>!x.Terminal)||queueBusy||scanning){if(MessageBox.Show(this,"Есть незавершённые передачи. Выйти? Очередь продолжится при следующем запуске, явные паузы сохранятся.","Выход",MessageBoxButtons.OKCancel)!=DialogResult.OK)return;}exiting=true;Application.Exit();}
}
