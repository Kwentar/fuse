using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

sealed class RelayEndpoint {
    public readonly string Address, Host, Port, Peer;
    public string Name;
    public string Title { get { return Name!=""?Name:Host; } }
    public string Description { get { return Name!=""?Host+"  ·  TCP "+Port:"Порт "+Port+"  ·  TCP"; } }
    public RelayEndpoint(string address,string name="") {
        Address=address;Name=name??"";
        var parts=address.Split('/');
        Host=parts.Length>=7&&parts[2]!=""?parts[2]:"Сервер relay";
        Port=parts.Length>=7?parts[4]:"?";Peer=parts.Last();
    }
}

// Names belong only to this Windows profile. The shared message always contains the original address.
sealed class RelayNames {
    readonly string path;
    readonly Dictionary<string,string> names;
    public RelayNames(string profile) {
        path=Path.Combine(profile,"windows-relay-names.json");
        names=File.Exists(path)?Data.Serializer().Deserialize<Dictionary<string,string>>(File.ReadAllText(path)):new Dictionary<string,string>();
        if(names==null)throw new IOException("Не удалось прочитать названия серверов.");
    }
    public RelayEndpoint Describe(string address) {
        var relay=new RelayEndpoint(address);string value;
        if(names.TryGetValue(relay.Peer,out value))relay.Name=value;
        return relay;
    }
    public void Save(RelayEndpoint relay,string value) {
        value=value.Trim();if(relay.Name==value)return;
        var updated=new Dictionary<string,string>(names);
        if(value=="")updated.Remove(relay.Peer);else updated[relay.Peer]=value;
        string temp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
        try {
            File.WriteAllText(temp,Data.Serializer().Serialize(updated));
            if(File.Exists(path))File.Replace(temp,path,null);else File.Move(temp,path);
        } finally { if(File.Exists(temp))File.Delete(temp); }
        if(value=="")names.Remove(relay.Peer);else names[relay.Peer]=value;
        relay.Name=value;
    }
}

enum RelayView { Share, Import, Settings }

sealed class RelayDialog : Form {
    readonly RelayView view;
    readonly TableLayoutPanel rows;
    readonly List<RelayEndpoint> servers=new List<RelayEndpoint>();
    readonly Dictionary<string,CheckBox> choices=new Dictionary<string,CheckBox>();
    readonly Dictionary<string,Label> indicators=new Dictionary<string,Label>();
    readonly HashSet<string> saved;
    readonly Func<string,Task<string>> probe;
    readonly Button primary,selectAll,refresh;
    readonly Label caption;
    readonly CheckBox bootstrap;
    readonly System.Windows.Forms.Timer timer=new System.Windows.Forms.Timer{Interval=30000};
    readonly Font titleFont=new Font("Segoe UI Semibold",18);
    public Action<RelayEndpoint> Details;
    public Action Add,Deploy;
    public Func<Task> Restart;
    bool checking;
    public string[] SelectedAddresses {get{return servers.Where(r=>choices.ContainsKey(r.Address)&&choices[r.Address].Checked).Select(r=>r.Address).ToArray();}}
    public bool UseBootstrap {get{return bootstrap.Checked;}}

    internal static TableLayoutPanel Column() {
        var t=new TableLayoutPanel{ColumnCount=1,AutoSize=true,AutoSizeMode=AutoSizeMode.GrowAndShrink,Dock=DockStyle.Top,Margin=Padding.Empty};
        t.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));return t;
    }
    internal static void Append(TableLayoutPanel column,Control control,SizeType size=SizeType.AutoSize) {
        int row=column.RowCount++;column.RowStyles.Add(new RowStyle(size,size==SizeType.Percent?100:0));column.Controls.Add(control,0,row);
    }
    internal static Label LabelFor(string text,Font font,Color color) {
        return new Label{Text=text,Font=font,ForeColor=color,AutoSize=true,UseMnemonic=false,Margin=Padding.Empty,Anchor=AnchorStyles.Left};
    }
    internal static Button ButtonFor(string text,Action action,bool accent=false) {
        var b=Theme.Button(text,action);b.Padding=new Padding(12,5,12,5);b.MinimumSize=new Size(40,34);
        b.BackColor=accent?Theme.Accent:Theme.Soft;b.ForeColor=accent?Color.White:Theme.Ink;return b;
    }
    internal static FlowLayoutPanel Bar() {
        return new FlowLayoutPanel{AutoSize=true,AutoSizeMode=AutoSizeMode.GrowAndShrink,Dock=DockStyle.Fill,Margin=Padding.Empty,WrapContents=true};
    }
    internal static void Setup(Form f,string title,int width,int height) {
        f.Text=title+" — Fuse";f.Font=Theme.Body;f.BackColor=Theme.Canvas;
        f.AutoScaleDimensions=new SizeF(96,96);f.AutoScaleMode=AutoScaleMode.Dpi;
        f.StartPosition=FormStartPosition.CenterParent;f.MinimizeBox=false;f.MaximizeBox=false;f.ShowInTaskbar=false;
        f.ClientSize=new Size(width,height);f.MinimumSize=new Size(Math.Min(width,470),Math.Min(height,285))+(f.Size-f.ClientSize);
    }
    public RelayDialog(RelayView view,string contact,IEnumerable<RelayEndpoint> items,IEnumerable<string> known,Func<string,Task<string>> probe) {
        this.view=view;this.probe=probe;saved=new HashSet<string>(known);var initial=items.ToList();
        string heading=view==RelayView.Share?"Поделиться серверами":view==RelayView.Import?"Серверы из чата":"Серверы relay";
        Setup(this,heading,580,186+Math.Max(1,Math.Min(4,initial.Count))*66+(view==RelayView.Settings?30:0));
        var layout=Column();layout.AutoSize=false;layout.Dock=DockStyle.Fill;layout.Padding=new Padding(20,14,20,14);Controls.Add(layout);
        Append(layout,LabelFor(heading,titleFont,Theme.Ink));
        caption=LabelFor(view==RelayView.Share?"Получатель · "+contact:view==RelayView.Import?"Выберите серверы для добавления":"Помогают связаться, когда прямое соединение недоступно.",Theme.Small,Theme.Muted);
        caption.AutoEllipsis=true;caption.AutoSize=false;caption.Dock=DockStyle.Top;caption.Height=Theme.Small.Height+6;Append(layout,caption);
        var toolbar=Bar();toolbar.Margin=new Padding(0,9,0,7);Append(layout,toolbar);
        selectAll=ButtonFor("Выбрать все",ToggleAll);
        if(view==RelayView.Settings){
            toolbar.Controls.Add(ButtonFor("Развернуть на сервере…",()=>{if(Deploy!=null)Deploy();},true));
            toolbar.Controls.Add(ButtonFor("Добавить по адресу…",()=>{if(Add!=null)Add();}));
        }
        else toolbar.Controls.Add(selectAll);
        refresh=ButtonFor("Проверить связь",async()=>await CheckHealth());toolbar.Controls.Add(refresh);

        var scroll=new Panel{Dock=DockStyle.Fill,AutoScroll=true,Margin=Padding.Empty,TabStop=false};
        rows=Column();scroll.Controls.Add(rows);Append(layout,scroll,SizeType.Percent);
        bootstrap=new CheckBox{Text="Использовать также для поиска контактов",AutoSize=true,Checked=true,Margin=new Padding(0,6,0,3)};
        if(view==RelayView.Import)Append(layout,bootstrap);
        var footer=Bar();footer.FlowDirection=FlowDirection.RightToLeft;footer.Margin=new Padding(0,10,0,0);Append(layout,footer);
        primary=ButtonFor("",()=>{if(view!=RelayView.Settings)DialogResult=DialogResult.OK;else if(Restart!=null)RestartClick();},true);
        primary.Text=view==RelayView.Settings?"Перезапустить сеть":"Отправить";footer.Controls.Add(primary);
        var cancel=ButtonFor(view==RelayView.Settings?"Готово":"Отмена",()=>DialogResult=DialogResult.Cancel);footer.Controls.Add(cancel);CancelButton=cancel;
        if(view!=RelayView.Settings)AcceptButton=primary;
        SetServers(initial);Shown+=async(s,e)=>{await CheckHealth();if(!IsDisposed)timer.Start();};timer.Tick+=async(s,e)=>await CheckHealth();
    }
    async void RestartClick() {try{primary.Enabled=false;await Restart();await CheckHealth();}catch(Exception e){Feedback(e.Message);}finally{if(!IsDisposed)primary.Enabled=true;}}
    public void Feedback(string text){if(!IsDisposed)caption.Text=text;}
    public void SetServers(IEnumerable<RelayEndpoint> items) {
        rows.SuspendLayout();foreach(Control c in rows.Controls.Cast<Control>().ToArray())c.Dispose();
        rows.RowStyles.Clear();rows.RowCount=0;servers.Clear();choices.Clear();indicators.Clear();
        servers.AddRange(items);if(view==RelayView.Settings){saved.Clear();foreach(var r in servers)saved.Add(r.Address);}
        foreach(var r in servers)Append(rows,Card(r));
        if(servers.Count==0)Append(rows,LabelFor("Пока нет сохранённых серверов",Theme.Body,Theme.Muted));
        rows.ResumeLayout(true);UpdateSelection();
    }
    Control Card(RelayEndpoint relay) {
        var card=new TableLayoutPanel{AutoSize=true,AutoSizeMode=AutoSizeMode.GrowAndShrink,Dock=DockStyle.Top,ColumnCount=3,RowCount=2,
            BackColor=Color.White,Margin=new Padding(0,0,0,6),Padding=new Padding(12,8,10,8)};
        card.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));card.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));card.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        card.RowStyles.Add(new RowStyle(SizeType.AutoSize));card.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        if(view!=RelayView.Settings){
            var check=new CheckBox{AutoSize=true,Text="",Checked=true,AccessibleName=relay.Title,Anchor=AnchorStyles.Left,Margin=new Padding(0,2,10,2)};
            choices.Add(relay.Address,check);card.Controls.Add(check,0,0);card.SetRowSpan(check,2);check.CheckedChanged+=(s,e)=>UpdateSelection();
        }
        var host=LabelFor(relay.Title,Theme.Heading,Theme.Ink);host.AutoSize=false;host.AutoEllipsis=true;host.Dock=DockStyle.Fill;host.Height=Theme.Heading.Height+4;
        card.Controls.Add(host,1,0);var ep=LabelFor(relay.Description,Theme.Small,Theme.Muted);ep.AutoSize=false;ep.AutoEllipsis=true;ep.Dock=DockStyle.Fill;ep.Height=Theme.Small.Height+4;card.Controls.Add(ep,1,1);
        var status=LabelFor("",Theme.Small,Theme.Muted);status.Padding=new Padding(6,1,6,1);status.Anchor=AnchorStyles.Right;
        indicators.Add(relay.Address,status);SetHealth(status,saved.Contains(relay.Address)?"checking":"unsaved");card.Controls.Add(status,2,0);
        var more=new LinkLabel{Text="Подробнее",Font=Theme.Small,AutoSize=true,Anchor=AnchorStyles.Right,LinkColor=Theme.Accent,ActiveLinkColor=Theme.Ink,LinkBehavior=LinkBehavior.HoverUnderline,Margin=new Padding(0,3,6,0),AccessibleName="Подробнее о "+relay.Title};
        more.LinkClicked+=(s,e)=>{if(Details!=null)Details(relay);};card.Controls.Add(more,2,1);
        if(view!=RelayView.Settings){host.Cursor=ep.Cursor=Cursors.Hand;host.Click+=delegate{choices[relay.Address].Checked=!choices[relay.Address].Checked;};ep.Click+=delegate{choices[relay.Address].Checked=!choices[relay.Address].Checked;};}
        return card;
    }
    static void SetHealth(Label label,string state) {
        string text=HealthText(state);Color ink,fill;
        switch(state){
        case "reserved":case "available":text="● "+text;ink=Color.FromArgb(24,99,60);fill=Color.FromArgb(226,244,232);break;
        case "unreachable":text="● "+text;ink=Color.FromArgb(151,50,42);fill=Color.FromArgb(251,232,228);break;
        case "unsupported":ink=Theme.Accent;fill=Theme.Sent;break;
        default:ink=Theme.Muted;fill=Theme.Soft;break;
        }
        label.Text=text;label.ForeColor=ink;label.BackColor=fill;
    }
    internal static string HealthText(string state) {
        switch(state){case "reserved":return "Подключён";case "available":return "Доступен";case "unreachable":return "Не отвечает";
            case "unsupported":return "Нет службы relay";case "unsaved":return "Не добавлен";case "checking":return "Проверяем…";default:return "Не проверен";}
    }
    public async Task CheckHealth() {
        if(checking||IsDisposed||probe==null)return;checking=true;refresh.Enabled=false;
        try {
            using(var slots=new SemaphoreSlim(4)) {
                await Task.WhenAll(servers.Where(r=>saved.Contains(r.Address)).Select(async r=>{
                    await slots.WaitAsync();try{
                        if(IsDisposed)return;
                        string result;try{result=await probe(r.Address);}catch{result="unknown";}
                        Label label;if(!IsDisposed&&indicators.TryGetValue(r.Address,out label))SetHealth(label,result);
                    }finally{slots.Release();}
                }).ToArray());
            }
        }finally{checking=false;if(!IsDisposed)refresh.Enabled=true;}
    }
    void ToggleAll(){bool select=choices.Values.Any(c=>!c.Checked);foreach(var c in choices.Values)c.Checked=select;}
    void UpdateSelection(){
        if(view==RelayView.Settings)return;
        int count=choices.Values.Count(c=>c.Checked);
        primary.Enabled=count>0;primary.Text=(view==RelayView.Share?"Отправить":"Добавить")+(count>0?" ("+count+")":"");
        selectAll.Text=count>0&&count==choices.Count?"Снять выбор":"Выбрать все";
    }
    protected override void Dispose(bool disposing){if(disposing){timer.Dispose();titleFont.Dispose();}base.Dispose(disposing);}
}
