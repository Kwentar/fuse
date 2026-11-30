using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Drawing.Drawing2D;
using System.Text.RegularExpressions;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

static class Theme {
    public static readonly Color Ink=Color.FromArgb(37,38,44), Muted=Color.FromArgb(94,96,105),
        Canvas=Color.FromArgb(248,247,243), Rail=Color.FromArgb(31,33,41), RailText=Color.FromArgb(229,230,234),
        Soft=Color.FromArgb(240,239,235), Accent=Color.FromArgb(177,65,13), Signal=Color.FromArgb(255,147,76),
        Selected=Color.FromArgb(72,51,42), Sent=Color.FromArgb(255,231,207);
    public static readonly Font Body=new Font("Segoe UI",11), Small=new Font("Segoe UI",9),
        Heading=new Font("Segoe UI Semibold",11), Glyph=new Font("Segoe MDL2 Assets",12);
    public static Label Label(string text) {
        return new Label{Text=text,AutoSize=true,ForeColor=Ink,Margin=new Padding(0,4,4,4)};
    }
    public static Button Button(string text,Action action) {
        var button=new SurfaceButton{Text=text,AutoSize=true,AutoSizeMode=AutoSizeMode.GrowAndShrink,
            MinimumSize=new Size(30,29),Padding=new Padding(6,1,6,1),Font=Small,FlatStyle=FlatStyle.Flat,
            BackColor=Soft,ForeColor=Ink,Cursor=Cursors.Hand,Margin=new Padding(2)};
        button.FlatAppearance.BorderSize=0;button.Click+=(s,e)=>action();return button;
    }
    public static GraphicsPath Rounded(Rectangle bounds,int radius) {
        int d=Math.Max(1,Math.Min(radius*2,Math.Min(bounds.Width,bounds.Height)));
        var path=new GraphicsPath();
        path.AddArc(bounds.Left,bounds.Top,d,d,180,90);
        path.AddArc(bounds.Right-d,bounds.Top,d,d,270,90);
        path.AddArc(bounds.Right-d,bounds.Bottom-d,d,d,0,90);
        path.AddArc(bounds.Left,bounds.Bottom-d,d,d,90,90);path.CloseFigure();return path;
    }
    public static void DrawSignal(Graphics g,Rectangle bounds) {
        var state=g.Save();g.SmoothingMode=SmoothingMode.AntiAlias;
        g.TranslateTransform(bounds.X,bounds.Y);g.ScaleTransform(bounds.Width/40f,bounds.Height/40f);
        using(var fill=new SolidBrush(Signal))using(var pen=new Pen(Signal,2.8f)){
            pen.StartCap=pen.EndCap=LineCap.Round;
            g.FillEllipse(fill,17,17,6,6);
            foreach(int radius in new[]{8,14})foreach(int start in new[]{-52,128})
                g.DrawArc(pen,20-radius,20-radius,2*radius,2*radius,start,104);
        }g.Restore(state);
    }
    public static void Avatar(Graphics g,Rectangle bounds,string name) {
        Color[] colors={Color.FromArgb(123,78,61),Color.FromArgb(77,94,126),Color.FromArgb(98,79,115),Color.FromArgb(76,102,99)};
        int hash=0;foreach(char ch in name)hash=(hash*31+ch)&0x7fffffff;
        using(var brush=new SolidBrush(colors[hash%colors.Length])){
            g.SmoothingMode=SmoothingMode.AntiAlias;g.FillEllipse(brush,bounds);
        }
        string initials=String.Concat(name.Split(new[]{' '},StringSplitOptions.RemoveEmptyEntries).Take(2)
            .Select(word=>System.Globalization.StringInfo.GetNextTextElement(word).ToUpperInvariant()));
        TextRenderer.DrawText(g,initials,Heading,bounds,Color.White,TextFormatFlags.HorizontalCenter|TextFormatFlags.VerticalCenter|TextFormatFlags.NoPadding);
    }
    public static FlowLayoutPanel Flow() { return new FlowLayoutPanel{AutoSize=true,Dock=DockStyle.Top,WrapContents=true,Margin=new Padding(0),Padding=new Padding(0)}; }
}

// Shell extraction happens on a background STA, never in the scrolling UI.
static class Thumbnails {
    [ComImport,Guid("bcc18b79-ba16-442f-80c4-8a59c30c463b"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface ImageFactory { [PreserveSig] int GetImage(Size size,int flags,out IntPtr bitmap); }
    [DllImport("shell32.dll",CharSet=CharSet.Unicode,PreserveSig=true)]
    static extern int SHCreateItemFromParsingName(string path,IntPtr context,ref Guid iid,[MarshalAs(UnmanagedType.Interface)] out ImageFactory factory);
    [DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr handle);
    static readonly BlockingCollection<Action> jobs=new BlockingCollection<Action>();
    static readonly Dictionary<string,Task<Bitmap>> cache=new Dictionary<string,Task<Bitmap>>();
    static readonly Queue<string> order=new Queue<string>();
    static Thumbnails() { var worker=new Thread(()=>{foreach(var job in jobs.GetConsumingEnumerable())job();}){IsBackground=true,Name="Fuse thumbnails"};worker.SetApartmentState(ApartmentState.STA);worker.Start(); }
    public static async Task<Bitmap> Get(string path) {
        string key;
        try {var info=new FileInfo(path);if(!info.Exists)return null;key=path+"|"+info.Length+"|"+info.LastWriteTimeUtc.Ticks;}catch(Exception){return null;}
        Task<Bitmap> task;
        lock(cache) {
            if(!cache.TryGetValue(key,out task)) {
                var completion=new TaskCompletionSource<Bitmap>();task=completion.Task;cache[key]=task;order.Enqueue(key);
                jobs.Add(()=>completion.TrySetResult(Load(path)));
                while(order.Count>128){string old=order.Dequeue();Task<Bitmap> removed=cache[old];cache.Remove(old);var cleanup=removed.ContinueWith(t=>{lock(cache){if(t.Result!=null)t.Result.Dispose();}});}
            }
        }
        if(await Task.WhenAny(task,Task.Delay(5000))!=task)return null;
        lock(cache) {Task<Bitmap> current;if(!cache.TryGetValue(key,out current)||current!=task)return null;return task.Result==null?null:new Bitmap(task.Result);}
    }
    static Bitmap Load(string path) {
        ImageFactory factory=null;IntPtr handle=IntPtr.Zero;
        try {Guid iid=typeof(ImageFactory).GUID;if(SHCreateItemFromParsingName(path,IntPtr.Zero,ref iid,out factory)<0)return null;
            if(factory.GetImage(new Size(160,120),0,out handle)<0||handle==IntPtr.Zero)return null;
            using(var image=Image.FromHbitmap(handle))return new Bitmap(image);
        }catch(Exception){return null;}finally{if(handle!=IntPtr.Zero)DeleteObject(handle);if(factory!=null)Marshal.ReleaseComObject(factory);}
    }
}

sealed class CardList : FlowLayoutPanel {
    bool fitting;
    public CardList(){DoubleBuffered=true;Dock=DockStyle.Fill;AutoScroll=true;FlowDirection=FlowDirection.TopDown;WrapContents=false;BackColor=Color.White;Padding=new Padding(8);Resize+=(s,e)=>Fit();Layout+=(s,e)=>Fit();}
    public void Fit(){if(fitting)return;fitting=true;try{int width=Math.Max(120,ClientSize.Width-Padding.Horizontal-SystemInformation.VerticalScrollBarWidth-6);foreach(Control card in Controls)if(card.Width!=width)card.Width=width;}finally{fitting=false;}}
    public void ClearCards(){foreach(Control c in Controls.Cast<Control>().ToArray())c.Dispose();Controls.Clear();}
}

sealed class FileCard : Panel {
    public Transfer Item;
    public readonly CheckBox Selected=new CheckBox{Width=22,Dock=DockStyle.Right};
    public readonly Label Title=Theme.Label(""), Details=Theme.Label("");
    public readonly ProgressBar Progress=new ProgressBar{Dock=DockStyle.Fill,Height=8};
    readonly PictureBox preview=new PictureBox{Dock=DockStyle.Fill,SizeMode=PictureBoxSizeMode.Zoom};
    readonly Button open,copy,reveal,pause,cancel;
    readonly FlowLayoutPanel buttons=Theme.Flow();
    readonly TableLayoutPanel layout=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=2,RowCount=4,Padding=new Padding(8)};
    string observedPath=null, imagePath="", baseDetails="";
    DateTime nextProbe;bool available,probePending;
    readonly ContextMenuStrip fileMenu;
    readonly ToolTip fileTip=new ToolTip();
    readonly bool compact;
    public FileCard(Transfer item,bool small,Action<string,Transfer> action) {
        compact=small;DoubleBuffered=true;BackColor=small?Theme.Rail:Color.White;
        Margin=new Padding(0,0,0,small?1:8);layout.Padding=small?new Padding(4,4,2,4):new Padding(12,7,12,7);
        Title.ForeColor=small?Theme.RailText:Theme.Ink;
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute,small?43:102));layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute,small?22:26));layout.RowStyles.Add(new RowStyle(SizeType.Absolute,small?36:38));layout.RowStyles.Add(new RowStyle(SizeType.Absolute,20));layout.RowStyles.Add(new RowStyle(SizeType.Percent,100));Controls.Add(layout);
        layout.BackColor=BackColor;layout.Controls.Add(preview,0,0);layout.SetRowSpan(preview,small?3:4);
        Title.AutoSize=false;Title.Dock=DockStyle.Fill;Title.AutoEllipsis=true;Title.Font=small?Theme.Small:Theme.Heading;var heading=new Panel{Dock=DockStyle.Fill};heading.Controls.Add(Title);heading.Controls.Add(Selected);Selected.Visible=!small;layout.Controls.Add(heading,1,0);preview.Paint+=(sender,e)=>{
            if(preview.Image!=null||Item==null)return;
            var box=new Rectangle(1,Math.Max(1,(preview.Height-30)/2),Math.Max(2,preview.Width-2),30);
            using(var path=Theme.Rounded(box,6))using(var brush=new SolidBrush(small?Color.FromArgb(58,61,73):Theme.Soft))e.Graphics.FillPath(brush,path);
            string ext=Path.GetExtension(Item.Name).TrimStart('.').ToUpperInvariant();
            TextRenderer.DrawText(e.Graphics,ext.Length==0?"FILE":ext,Theme.Small,box,small?Theme.Signal:Theme.Accent,TextFormatFlags.HorizontalCenter|TextFormatFlags.VerticalCenter|TextFormatFlags.EndEllipsis);
        };
        Details.AutoSize=false;Details.Dock=DockStyle.Fill;Details.ForeColor=small?Color.FromArgb(188,190,202):Theme.Muted;Details.Font=Theme.Small;Details.AutoEllipsis=true;layout.Controls.Add(Details,1,1);
        layout.Controls.Add(Progress,1,2);buttons.Dock=DockStyle.Fill;layout.Controls.Add(buttons,small?0:1,3);if(small)layout.SetColumnSpan(buttons,2);
        open=Theme.Button("Открыть",()=>action("open",Item));copy=Theme.Button("Копировать",()=>action("copy",Item));reveal=Theme.Button("Показать в проводнике",()=>action("reveal",Item));
        pause=Theme.Button("Пауза",()=>action(Item.State=="paused"||Item.State=="error"?"resume":"pause",Item));cancel=Theme.Button("Отменить",()=>action("cancel",Item));
        open.ForeColor=Theme.Accent;open.BackColor=Color.FromArgb(251,238,224);
        copy.AccessibleName=copy.Text;reveal.AccessibleName=reveal.Text;
        fileTip.SetToolTip(copy,copy.Text);fileTip.SetToolTip(reveal,reveal.Text);
        copy.Text="\uE8C8";reveal.Text="\uE838";copy.Font=reveal.Font=Theme.Glyph;
        copy.BackColor=reveal.BackColor=Color.White;
        buttons.Controls.AddRange(small?new Control[]{open,pause,cancel}:new Control[]{open,copy,reveal,pause,cancel});
        if(!small){
            Padding=new Padding(5);BackColor=Theme.Canvas;
            Paint+=(s,e)=>{
                if(Width<12||Height<12)return;
                e.Graphics.SmoothingMode=SmoothingMode.AntiAlias;
                using(var path=Theme.Rounded(new Rectangle(0,0,Width-1,Height-1),12))
                using(var brush=new SolidBrush(Color.White))
                using(var pen=new Pen(Color.FromArgb(224,220,212))){e.Graphics.FillPath(brush,path);e.Graphics.DrawPath(pen,path);}
            };
        }
        var menu=fileMenu=new ContextMenuStrip();menu.Items.Add("Открыть",null,(s,e)=>action("open",Item));menu.Items.Add("Копировать файл",null,(s,e)=>action("copy",Item));menu.Items.Add("Показать в проводнике",null,(s,e)=>action("reveal",Item));menu.Items.Add("Удалить на этом устройстве…",null,(s,e)=>action("delete",Item));
        ContextMenuStrip=menu;foreach(Control c in new Control[]{preview,Title,Details})c.ContextMenuStrip=menu;
        if(small){
            foreach(Control target in new Control[]{this,Title,Details,preview,layout,heading}){
                target.Cursor=Cursors.Hand;target.Click+=(sender,e)=>{if(Item.Finished)action("open",Item);};
            }
        }
        menu.Opening+=(sender,e)=>{for(int i=0;i<3;i++)menu.Items[i].Enabled=available;};
        Update(item);Resize+=(s,e)=>Fit();
    }
    bool SameDisplay(Transfer other){
        return Item!=null&&Item.Key==other.Key&&Item.Name==other.Name&&Item.Time==other.Time&&
            Item.Completed==other.Completed&&Item.Size==other.Size&&Item.Done==other.Done&&
            Item.State==other.State&&Item.Error==other.Error&&Item.Route==other.Route&&
            (int)Item.Speed==(int)other.Speed&&Item.LocalPath==other.LocalPath;
    }
    public void Update(Transfer item) {
        if(SameDisplay(item)&&observedPath==item.LocalPath&&Title.Text==item.Name){
            Item=item;
            if(item.Finished&&!probePending&&DateTime.UtcNow>=nextProbe)ProbeFile(item.LocalPath);
            return;
        }
        bool newName=Item==null||Item.Name!=item.Name;
        Item=item;Title.Text=item.Name;
        if(newName){fileTip.SetToolTip(Title,item.Name);preview.Invalidate();}
        string state=String.IsNullOrEmpty(item.Error)?Display.State(item.State):"Ошибка: "+item.Error;
        string summary=Display.Bytes(item.Size)+"   ·   "+item.DateLabel;
        if(compact&&item.Finished)summary=Display.Bytes(item.Size)+"   ·   "+(String.IsNullOrEmpty(item.Completed)?"Добавлен ":"")+Display.DateValue(item.EventTime).ToLocalTime().ToString("dd MMM");
        int percent=(int)Math.Max(0,Math.Min(100,item.Size<=0?0:100.0*item.Done/item.Size));
        baseDetails=item.Finished?summary:item.Terminal?state:state+"  "+percent+"%   ·   "+Display.Bytes(item.Speed)+"/с";
        if(!item.Terminal&&!compact)baseDetails+="\n"+summary+"   ·   "+Display.Route(item.Route,"");
        Progress.Visible=!item.Terminal;Progress.Value=percent;
        open.Visible=copy.Visible=reveal.Visible=item.Finished&&!compact;
        pause.Visible=cancel.Visible=item.Direction=="out"&&!item.Terminal;
        pause.Text=item.State=="paused"||item.State=="error"?"Продолжить":"Пауза";
        buttons.Visible=!compact||!item.Terminal;
        layout.RowStyles[2].Height=item.Terminal?0:Math.Max(12,Progress.PreferredSize.Height);Fit();
        string path=item.LocalPath;
        if(observedPath!=path){observedPath=path;available=false;nextProbe=DateTime.MinValue;imagePath="";var old=preview.Image;preview.Image=null;if(old!=null)old.Dispose();}
        ShowAvailability();
        if(item.Finished&&!probePending&&DateTime.UtcNow>=nextProbe)ProbeFile(path);
    }
    void ShowAvailability(){
        Details.Text=baseDetails+(Item.Finished&&!available&&nextProbe>DateTime.MinValue?" · Файл недоступен":"");
        open.Enabled=copy.Enabled=reveal.Enabled=available;
    }
    async void ProbeFile(string path) {
        probePending=true;
        try{
            bool exists=await System.Threading.Tasks.Task.Run(()=>File.Exists(path));
            if(IsDisposed||path!=observedPath)return;
            available=exists;nextProbe=DateTime.UtcNow.AddSeconds(8);ShowAvailability();
            if(exists&&imagePath!=path){imagePath=path;await LoadThumbnail(path);}
        }finally{probePending=false;}
    }
    void Fit(){int width=Math.Max(100,ClientSize.Width-layout.Padding.Horizontal);int actions=compact&&Item.Terminal?0:buttons.GetPreferredSize(new Size(width,0)).Height;Height=(int)Math.Ceiling(layout.RowStyles[0].Height+layout.RowStyles[1].Height+layout.RowStyles[2].Height)+layout.Padding.Vertical+Padding.Vertical+actions+(compact?1:6);}
    async Task LoadThumbnail(string path) {
        Bitmap image=null;
        try{image=await Thumbnails.Get(path);if(image!=null&&!IsDisposed&&Item.LocalPath==path){var old=preview.Image;preview.Image=image;image=null;if(old!=null)old.Dispose();}}
        finally{if(image!=null)image.Dispose();}
    }
    protected override void Dispose(bool disposing){if(disposing){fileMenu.Dispose();fileTip.Dispose();if(compact){copy.Dispose();reveal.Dispose();}}if(disposing&&preview.Image!=null){preview.Image.Dispose();preview.Image=null;}base.Dispose(disposing);}
}

sealed class MessageCard : Panel {
    Button acceptRelay;
    public string ID, MessageText, State;
    public readonly string[] RelayAddresses;
    public bool CanReuse {get{return Controls[0]==body&&actions.Controls.Count==1;}}
    readonly LinkLabel body;
    readonly Label meta;
    readonly FlowLayoutPanel actions=Theme.Flow();
    Color fill;
    readonly ContextMenuStrip menu=new ContextMenuStrip();
    readonly ToolTip tips=new ToolTip();
    static readonly Regex WebLink=new Regex(@"https?://[^\s<>""“”]+",RegexOptions.IgnoreCase|RegexOptions.Compiled);
    public MessageCard(Dictionary<string,object> row,Action<string,string,string> action):this(ChatEvent.Message(row),action){}
    public MessageCard(ChatEvent row,Action<string,string,string> action) {
        DoubleBuffered=true;BackColor=Theme.Canvas;Font=Theme.Body;
        ID=row.MessageID;MessageText=row.Body;State=row.State;
        RelayAddresses=RelayShare.Parse(MessageText);
        string shown=RelayAddresses.Length==0?MessageText:RelayShare.Summary(MessageText,RelayAddresses,a=>new RelayEndpoint(a).Host);
        fill=row.Outgoing?Theme.Sent:Color.White;
        meta=Theme.Label(row.Time.ToLocalTime().ToString("dd MMM  ·  HH:mm")+(row.Outgoing?"   ✓ "+Display.State(State):""));
        meta.AutoSize=false;meta.AutoEllipsis=true;meta.Font=Theme.Small;meta.ForeColor=Theme.Muted;meta.BackColor=fill;
        body=new LinkLabel{Text=shown,UseMnemonic=false,BackColor=fill,ForeColor=Theme.Ink,Font=Theme.Body,
            AutoSize=false,LinkColor=Theme.Accent,ActiveLinkColor=Theme.Accent,LinkArea=new LinkArea(0,0)};
        if(RelayAddresses.Length==0&&MessageText.Length<=2500){
            SetLinks();
            body.LinkClicked+=(s,e)=>action("link",(string)e.Link.LinkData,ID);
        }
        Point selectStart=Point.Empty;
        body.MouseDown+=(s,e)=>{if(e.Button==MouseButtons.Left)selectStart=e.Location;};
        body.MouseMove+=(s,e)=>{
            if(e.Button==MouseButtons.Left && Math.Abs(e.X-selectStart.X)+Math.Abs(e.Y-selectStart.Y)>5){
                TextSelection.Begin(this,body.Bounds,body.Text,fill,selectStart,e.Location);
            }
        };
        // Large bodies keep native selection, scrolling and link handling.
        if(shown.Length>2500||shown.Count(c=>c=='\n')>12){
            var rich=new RichTextBox{Text=shown,BackColor=fill,Font=Theme.Body,ReadOnly=true,BorderStyle=BorderStyle.None,
                DetectUrls=true,ScrollBars=RichTextBoxScrollBars.Vertical};
            rich.LinkClicked+=(s,e)=>{if(Display.WebAddress(e.LinkText))action("link",e.LinkText,ID);};
            Controls.Add(rich);rich.ContextMenuStrip=menu;rich.Tag="long";
        }else Controls.Add(body);
        var copy=Theme.Button("\uE8C8",()=>action("copy",MessageText,ID));
        copy.Font=Theme.Glyph;copy.AccessibleName="Скопировать сообщение";copy.BackColor=fill;
        copy.Padding=Padding.Empty;copy.Margin=Padding.Empty;copy.MinimumSize=new Size(27,24);tips.SetToolTip(copy,"Скопировать");
        actions.Dock=DockStyle.None;actions.AutoSize=true;actions.BackColor=fill;actions.Controls.Add(copy);
        if(RelayAddresses.Length>0&&!row.Outgoing){
            acceptRelay=Theme.Button("Добавить relay",()=>action("relay",MessageText,ID));
            actions.Controls.Add(acceptRelay);
        }
        if(row.Outgoing&&State!="delivered")actions.Controls.Add(Theme.Button("Повторить",()=>action("retry",MessageText,ID)));
        menu.Items.Add("Скопировать",null,(s,e)=>action("copy",MessageText,ID));
        menu.Items.Add("Удалить на этом устройстве…",null,(s,e)=>action("delete",MessageText,ID));
        ContextMenuStrip=body.ContextMenuStrip=meta.ContextMenuStrip=menu;
        Controls.Add(meta);Controls.Add(actions);
        Resize+=(s,e)=>Fit();Fit();
    }
    void SetLinks() {
        body.Links.Clear();
            foreach(Match match in WebLink.Matches(MessageText)){
                string link=match.Value.TrimEnd('.',',',';',':','!','?','»');
                while(link.EndsWith(")")&&link.Count(c=>c==')')>link.Count(c=>c=='('))link=link.Substring(0,link.Length-1);
                if(Display.WebAddress(link))body.Links.Add(match.Index,link.Length,link);
            }
    }
    public static bool Reusable(ChatEvent row){
        return row.File==null&&row.Body.Length<=2500&&row.Body.Count(c=>c=='\n')<=12
            && RelayShare.Parse(row.Body).Length==0&&(!row.Outgoing||row.State=="delivered");
    }
    public void Rebind(ChatEvent row){
        TextSelection.Close(this);ID=row.MessageID;MessageText=row.Body;State=row.State;fill=row.Outgoing?Theme.Sent:Color.White;
        body.Text=MessageText;SetLinks();
        body.BackColor=meta.BackColor=actions.BackColor=actions.Controls[0].BackColor=fill;
        meta.Text=row.Time.ToLocalTime().ToString("dd MMM  ·  HH:mm")+(row.Outgoing?"   ✓ "+Display.State(State):"");
        Fit();Invalidate();
    }
    public int PreferredBubbleWidth(int max) {
        int textWidth=body.Text.Length>500?max:TextRenderer.MeasureText(body.Text,Font).Width+44;
        int footer=meta.GetPreferredSize(Size.Empty).Width+actions.PreferredSize.Width+38;
        return Math.Min(max,Math.Max(textWidth,footer));
    }
    public bool DescribeRelays(Func<string,string> describe,Func<string,bool> configured) {
        if(RelayAddresses.Length==0)return false;
        bool added=RelayAddresses.All(configured);
        bool changed=acceptRelay!=null&&acceptRelay.Enabled==added;
        if(changed){acceptRelay.Enabled=!added;acceptRelay.Text=added?"Добавлено":"Добавить relay";}
        string summary=RelayShare.Summary(MessageText,RelayAddresses,describe);if(body.Text==summary&&!changed)return false;
        body.Text=summary;if(Controls[0] is RichTextBox)Controls[0].Text=summary;Fit();return true;
    }
    void Fit() {
        int inner=Math.Max(64,Width-32);
        int lineHeight=TextRenderer.MeasureText("Ag",Font).Height;
        int h=Math.Max(lineHeight+4,body.GetPreferredSize(new Size(inner,0)).Height+3);
        var content=Controls[0];
        if(content is RichTextBox)h=Math.Min(230,Math.Max(lineHeight+4,h));
        content.SetBounds(16,12,inner,h);
        var size=actions.GetPreferredSize(new Size(inner,0));
        int footTop=h+14;
        actions.SetBounds(Width-12-size.Width,footTop,size.Width,size.Height);
        meta.SetBounds(16,footTop,Math.Max(20,actions.Left-20),size.Height);
        meta.TextAlign=ContentAlignment.MiddleLeft;
        int height=footTop+size.Height+6;if(Height!=height)Height=height;
    }
    protected override void OnPaintBackground(PaintEventArgs e) {
        e.Graphics.Clear(Theme.Canvas);
        if(Width<2||Height<2)return;
        e.Graphics.SmoothingMode=SmoothingMode.AntiAlias;
        using(var path=Theme.Rounded(new Rectangle(0,0,Width-1,Height-1),13))
        using(var brush=new SolidBrush(fill))
        using(var pen=new Pen(Color.FromArgb(229,225,217))){
            e.Graphics.FillPath(brush,path);e.Graphics.DrawPath(pen,path);
        }
    }
    protected override void Dispose(bool disposing) {
        if(disposing){tips.Dispose();menu.Dispose();if(body.Parent==null)body.Dispose();}base.Dispose(disposing);
    }
}
