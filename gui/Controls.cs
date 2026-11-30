using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

static class Theme {
    public static readonly Color Ink=Color.FromArgb(35,40,48), Muted=Color.FromArgb(85,94,106), Accent=Color.FromArgb(202,82,12), Selected=Color.FromArgb(255,227,201);
    public static Label Label(string text) { return new Label{Text=text,AutoSize=true,ForeColor=Ink,Margin=new Padding(0,4,4,4)}; }
    public static Button Button(string text,Action action) { var b=new Button{Text=text,AutoSize=true,MinimumSize=new Size(60,30),FlatStyle=FlatStyle.Flat,BackColor=Color.FromArgb(242,244,247),ForeColor=Ink,Margin=new Padding(0,2,6,2)};b.FlatAppearance.BorderColor=Color.FromArgb(213,217,223);b.Click+=(s,e)=>action();return b; }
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
    public bool AtBottom {get{return VerticalScroll.Value+ClientSize.Height>=DisplayRectangle.Height-45;}}
    public void Fit(){if(fitting)return;fitting=true;try{int width=Math.Max(120,ClientSize.Width-Padding.Horizontal-SystemInformation.VerticalScrollBarWidth-6);foreach(Control card in Controls)if(card.Width!=width)card.Width=width;}finally{fitting=false;}}
    public void ScrollToEnd(){if(Controls.Count>0)ScrollControlIntoView(Controls[Controls.Count-1]);}
    public void ClearCards(){foreach(Control c in Controls.Cast<Control>().ToArray())c.Dispose();Controls.Clear();}
}

sealed class FileCard : Panel {
    public Transfer Item;
    public readonly CheckBox Selected=new CheckBox{Width=22,Dock=DockStyle.Right};
    public readonly Label Title=Theme.Label(""), Details=Theme.Label(""), Status=Theme.Label(""), Date=Theme.Label("");
    public readonly ProgressBar Progress=new ProgressBar{Dock=DockStyle.Fill,Height=8};
    readonly PictureBox preview=new PictureBox{Dock=DockStyle.Fill,SizeMode=PictureBoxSizeMode.Zoom};
    readonly Button open,copy,reveal,pause,cancel;
    readonly FlowLayoutPanel buttons=Theme.Flow();
    readonly TableLayoutPanel layout=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=2,RowCount=4,Padding=new Padding(8)};
    string imagePath="";bool thumbnailPending;
    readonly bool compact;
    public FileCard(Transfer item,bool small,Action<string,Transfer> action) {
        compact=small;DoubleBuffered=true;BackColor=Color.FromArgb(249,250,252);Margin=new Padding(0,0,0,8);BorderStyle=BorderStyle.FixedSingle;
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute,small?48:76));layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute,28));layout.RowStyles.Add(new RowStyle(SizeType.Absolute,44));layout.RowStyles.Add(new RowStyle(SizeType.Absolute,20));layout.RowStyles.Add(new RowStyle(SizeType.Percent,100));Controls.Add(layout);
        layout.Controls.Add(preview,0,0);layout.SetRowSpan(preview,3);
        Title.AutoSize=false;Title.Dock=DockStyle.Fill;Title.AutoEllipsis=true;Title.Font=new Font("Segoe UI",small?9:10,FontStyle.Bold);var heading=new Panel{Dock=DockStyle.Fill};heading.Controls.Add(Title);heading.Controls.Add(Selected);Selected.Visible=!small;layout.Controls.Add(heading,1,0);preview.Image=SystemIcons.Application.ToBitmap();
        Details.AutoSize=false;Details.Dock=DockStyle.Fill;Details.ForeColor=Theme.Muted;Details.Font=new Font("Segoe UI",8);layout.Controls.Add(Details,1,1);
        layout.Controls.Add(Progress,1,2);buttons.Dock=DockStyle.Fill;layout.Controls.Add(buttons,0,3);layout.SetColumnSpan(buttons,2);
        open=Theme.Button("Открыть",()=>action("open",Item));copy=Theme.Button("Копировать",()=>action("copy",Item));reveal=Theme.Button("Показать в проводнике",()=>action("reveal",Item));
        pause=Theme.Button("Пауза",()=>action(Item.State=="paused"||Item.State=="error"?"resume":"pause",Item));cancel=Theme.Button("Отменить",()=>action("cancel",Item));
        buttons.Controls.AddRange(small?new Control[]{open,pause,cancel}:new Control[]{open,copy,reveal,pause,cancel});
        var menu=new ContextMenuStrip();menu.Items.Add("Открыть",null,(s,e)=>action("open",Item));menu.Items.Add("Копировать файл",null,(s,e)=>action("copy",Item));menu.Items.Add("Показать в проводнике",null,(s,e)=>action("reveal",Item));menu.Items.Add("Удалить на этом устройстве…",null,(s,e)=>action("delete",Item));
        ContextMenuStrip=menu;foreach(Control c in new Control[]{preview,Title,Details})c.ContextMenuStrip=menu;
        Update(item);Resize+=(s,e)=>Fit();
    }
    public void Update(Transfer item) {
        Item=item;Title.Text=(item.Direction=="in"?"↓ ":"↑ ")+item.Name;
        string state=item.Error!=""?"Ошибка: "+item.Error:Display.State(item.State);
        Details.Text=Display.Bytes(item.Size)+" · "+item.DateLabel+"\n"+(item.Terminal?state:state+" · "+(item.Size==0?(item.Finished?100:0):Math.Min(100,100.0*item.Done/item.Size)).ToString("0.#")+"% · "+Display.Bytes(item.Speed)+"/с · "+Display.Route(item.Route,""));
        if(item.Finished&&!item.Available)Details.Text+=" · Файл недоступен";
        Progress.Visible=!item.Terminal;Progress.Value=item.Size==0?(item.Finished?100:0):(int)Math.Max(0,Math.Min(100,100.0*item.Done/item.Size));
        open.Visible=copy.Visible=reveal.Visible=item.Finished;open.Enabled=copy.Enabled=reveal.Enabled=item.Available;
        pause.Visible=cancel.Visible=item.Direction=="out"&&!item.Terminal;pause.Text=item.State=="paused"||item.State=="error"?"Продолжить":"Пауза";
        layout.RowStyles[2].Height=item.Terminal?0:Math.Max(16,Progress.PreferredSize.Height);Fit();
        if(item.Available&&imagePath!=item.LocalPath&&!thumbnailPending)LoadThumbnail(item.LocalPath);
    }
    void Fit(){int width=Math.Max(100,ClientSize.Width-layout.Padding.Horizontal);int actions=buttons.GetPreferredSize(new Size(width,0)).Height;Height=(int)Math.Ceiling(layout.RowStyles[0].Height+layout.RowStyles[1].Height+layout.RowStyles[2].Height)+layout.Padding.Vertical+actions+14;}
    async void LoadThumbnail(string path) {
        thumbnailPending=true;imagePath=path;Bitmap image=null;
        try{image=await Thumbnails.Get(path);if(image!=null&&!IsDisposed&&Item.LocalPath==path){var old=preview.Image;preview.Image=image;image=null;if(old!=null)old.Dispose();}}
        finally{if(image!=null)image.Dispose();thumbnailPending=false;}
    }
    protected override void Dispose(bool disposing){if(disposing&&preview.Image!=null){preview.Image.Dispose();preview.Image=null;}base.Dispose(disposing);}
}

sealed class MessageCard : Panel {
    public readonly string ID, MessageText;
    readonly RichTextBox text=new RichTextBox();readonly Label caption=Theme.Label("");readonly FlowLayoutPanel actions=Theme.Flow();
    public MessageCard(Dictionary<string,object> row,Action<string,string,string> action) {
        DoubleBuffered=true;BackColor=Data.Text(row,"direction")=="out"?Color.FromArgb(255,245,235):Color.FromArgb(246,248,251);Margin=new Padding(0,0,0,8);Padding=new Padding(10);
        ID=Data.Text(row,"message_id");var message=row["message"] as Dictionary<string,object>;MessageText=Data.Text(message,"text");
        caption.Text=(Data.Text(row,"direction")=="out"?"Вы":"Собеседник")+" · "+Display.Date(Data.Text(message,"timestamp"))+" · "+Display.State(Data.Text(row,"status"));caption.Dock=DockStyle.Top;caption.ForeColor=Theme.Muted;caption.Font=new Font("Segoe UI",8);
        text.Text=MessageText;text.ReadOnly=true;text.BorderStyle=BorderStyle.None;text.BackColor=BackColor;text.Font=new Font("Segoe UI",10);text.DetectUrls=true;text.ScrollBars=RichTextBoxScrollBars.Vertical;text.Dock=DockStyle.Top;
        text.LinkClicked+=(s,e)=>{if(Display.WebAddress(e.LinkText))action("link",e.LinkText,ID);};
        actions.Controls.Add(Theme.Button("Скопировать",()=>action("copy",MessageText,ID)));
        if(RelayShare.Parse(MessageText).Length>0)actions.Controls.Add(Theme.Button("Добавить relay…",()=>action("relay",MessageText,ID)));
        if(Data.Text(row,"direction")=="out"&&Data.Text(row,"status")!="delivered")actions.Controls.Add(Theme.Button("Повторить",()=>action("retry",MessageText,ID)));
        var menu=new ContextMenuStrip();menu.Items.Add("Скопировать",null,(s,e)=>action("copy",MessageText,ID));menu.Items.Add("Удалить на этом устройстве…",null,(s,e)=>action("delete",MessageText,ID));text.ContextMenuStrip=menu;ContextMenuStrip=menu;
        Controls.Add(actions);Controls.Add(text);Controls.Add(caption);Resize+=(s,e)=>Fit();Fit();
    }
    void Fit(){int width=Math.Max(140,Width-Padding.Horizontal);var measure=TextRenderer.MeasureText(MessageText,text.Font,new Size(width-22,Int32.MaxValue),TextFormatFlags.WordBreak|TextFormatFlags.TextBoxControl);text.Height=Math.Min(320,Math.Max(40,measure.Height+12));Height=Padding.Vertical+caption.PreferredHeight+text.Height+actions.GetPreferredSize(new Size(width,0)).Height+6;}
}
