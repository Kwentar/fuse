using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;

sealed class ChatEvent {
    public string Key, MessageID, Stamp, Body, State;
    public bool Outgoing;
    public DateTimeOffset Time;
    public DateTime LocalDay;
    public Transfer File;

    public static ChatEvent Message(Dictionary<string,object> row) {
        var message = (Dictionary<string,object>)row["message"];
        string stamp = Data.Text(message, "timestamp");
        var time=Display.DateValue(stamp);
        return new ChatEvent {
            Key = Data.Text(row,"direction")+":"+Data.Text(row,"message_id"), MessageID=Data.Text(row,"message_id"), Stamp = stamp, Time = time, LocalDay=time.LocalDateTime.Date,
            Body = Data.Text(message, "text"), Outgoing = Data.Text(row,"direction") == "out",
            State = Data.Text(row,"status")
        };
    }
    public static ChatEvent Attachment(Transfer item) {
        var time=Display.DateValue(item.Time);
        return new ChatEvent { Key = "file:" + item.Key, File = item, Stamp = item.Time,
            Outgoing = item.Direction == "out", Time = time, LocalDay=time.LocalDateTime.Date };
    }
}

// The scrollbar describes the entire history. Only one small panel of native controls
// moves when scrolling; rows outside a buffer around the viewport have no handles.
sealed class ConversationView : Panel {
    sealed class Surface : Panel { public Surface(){DoubleBuffered=true;} }
    readonly Surface strip = new Surface();
    readonly bool library;
    readonly HashSet<string> checkedFiles=new HashSet<string>();
    public IEnumerable<Transfer> SelectedFiles {get{return rows.Where(r=>checkedFiles.Contains(r.Key)).Select(r=>r.File);}}
    readonly VScrollBar scroll = new VScrollBar { Dock=DockStyle.Right, TabStop=false };
    readonly Dictionary<string,Control> live = new Dictionary<string,Control>();
    readonly Stack<MessageCard> spareLinks=new Stack<MessageCard>();
    readonly Stack<FileCard> spareFiles=new Stack<FileCard>();
    readonly Stack<PlainBubble> spare=new Stack<PlainBubble>();
    readonly Dictionary<string,int> measured = new Dictionary<string,int>();
    readonly Action<string,string,string> messageAction;
    readonly Action<string,Transfer> fileAction;
    readonly Action<Control> registerDrop;
    List<ChatEvent> rows = new List<ChatEvent>();
    int[] offsets = {12};
    bool[] dateStarts=new bool[0];
    int first=-1, last=-1, contentWidth, total;
    bool updating;
    public int LiveCount { get { return live.Count; } }
    public int RowCount { get { return rows.Count; } }
    public int Offset { get { return scroll.Value; } }
    int End { get { return Math.Max(0,total-ClientSize.Height); } }
    public bool AtBottom { get { return Offset >= End-4; } }
    public IEnumerable<Control> VisibleCards { get {return live.Values;} }
    public void UpdateRelayCards(Func<string,string> describe,Func<string,bool> configured) {
        bool changed=false;
        foreach(var card in live.Values.OfType<MessageCard>())if(card.DescribeRelays(describe,configured))changed=true;
        if(changed){first=-1;Realize();}
    }

    public ConversationView(Action<string,string,string> messages, Action<string,Transfer> files, Action<Control> drop,bool libraryMode=false) {
        library=libraryMode;
        messageAction=messages; fileAction=files; registerDrop=drop;
        DoubleBuffered=true; BackColor=Theme.Canvas; strip.BackColor=BackColor; Dock=DockStyle.Fill;
        Controls.Add(strip);Controls.Add(scroll);scroll.BringToFront();
        strip.Paint+=PaintDates;
        scroll.ValueChanged+=(s,e)=>Realize();
        SizeChanged+=(s,e)=>ResizeHistory();
        MouseWheel+=(s,e)=>Wheel(e);
        strip.MouseWheel+=(s,e)=>Wheel(e);
        TabStop=true;
    }
    protected override bool IsInputKey(Keys key) {
        return key==Keys.PageDown||key==Keys.PageUp||key==Keys.Home||key==Keys.End||base.IsInputKey(key);
    }
    protected override void OnKeyDown(KeyEventArgs e) {
        switch(e.KeyCode) {
            case Keys.Home: ScrollTo(0);break;
            case Keys.End: ScrollTo(End);break;
            case Keys.PageDown: ScrollTo(Offset+Height);break;
            case Keys.PageUp: ScrollTo(Offset-Height);break;
            default: base.OnKeyDown(e);return;
        }
        e.Handled=true;
    }
    void Wheel(MouseEventArgs e) {
        var handled=e as HandledMouseEventArgs;
        if(handled!=null&&handled.Handled)return;
        if(handled!=null)handled.Handled=true;
        int lines=SystemInformation.MouseWheelScrollLines;
        ScrollTo(Offset-e.Delta*(lines<0?Height:lines*Font.Height)/120);
    }
    public void ScrollTo(int y) { scroll.Value=Math.Max(0,Math.Min(End,y)); }
    internal static int BubbleWidth(int width) {return Math.Max(150, Math.Min(700,(int)(width*.80)));}
    void ResizeHistory() {
        if(updating||Width<=0)return;
        bool end=!library&&AtBottom;first=-1;
        int width=Math.Max(120,ClientSize.Width-SystemInformation.VerticalScrollBarWidth-36);
        if(width!=contentWidth){contentWidth=width;measured.Clear();first=-1;}
        LayoutOffsets();SetRange(end?End:Offset);Realize();
    }
    int IndexAt(int pixel) {
        if(rows.Count==0)return 0;
        int found=Array.BinarySearch(offsets,pixel);
        return Math.Min(rows.Count-1,Math.Max(0,found>=0?found:~found-1));
    }
    void LayoutOffsets() {
        offsets=new int[rows.Count+1];dateStarts=new bool[rows.Count];int y=14;
        DateTime previousDay=DateTime.MinValue;
        for(int i=0;i<rows.Count;i++){
            offsets[i]=y;int height;
            DateTime day=rows[i].LocalDay;
            dateStarts[i]=!library&&(i==0||day!=previousDay);
            if(dateStarts[i])y+=30;
            previousDay=day;
            if(!measured.TryGetValue(rows[i].Key,out height))height=rows[i].File!=null?128:80;
            y+=height+10;
        }
        offsets[rows.Count]=y;total=y+12;
    }
    void SetRange(int value) {
        bool previous=updating;updating=true;
        scroll.LargeChange=Math.Max(1,ClientSize.Height);
        scroll.Maximum=Math.Max(total-1,scroll.LargeChange-1);
        scroll.Visible=End>0; ScrollTo(value);
        updating=previous;
    }
    public void ShowRows(List<ChatEvent> next,bool reset,bool bottom) {
        bool same=!reset&&rows.Count==next.Count;
        if(same)for(int i=0;i<next.Count;i++){
            if(rows[i].Key!=next[i].Key||rows[i].State!=next[i].State||rows[i].Body!=next[i].Body||rows[i].Stamp!=next[i].Stamp||rows[i].Outgoing!=next[i].Outgoing){same=false;break;}
        }
        if(same){
            bool keepBottom=bottom||!library&&AtBottom;
            int anchorIndex=IndexAt(Offset),distance=Offset-offsets[anchorIndex];
            bool resized=false;rows=next;
            foreach(var pair in live){
                var card=pair.Value as FileCard;
                if(card==null)continue;
                int rowIndex=(int)card.Tag;card.Update(rows[rowIndex].File);
                if(measured[pair.Key]!=card.Height){measured[pair.Key]=card.Height;resized=true;}
            }
            if(resized){
                first=-1;LayoutOffsets();SetRange(keepBottom?End:offsets[anchorIndex]+distance);Realize();
            }else if(bottom)ScrollTo(End);
            if(rows.Count==0)Invalidate();
            return;
        }
        bool follow=bottom||!library&&AtBottom;
        int anchor=IndexAt(Offset),delta=Offset-offsets[anchor];
        string anchorKey=rows.Count==0?null:rows[anchor].Key;
        var nextByKey=next.ToDictionary(row=>row.Key);
        checkedFiles.IntersectWith(nextByKey.Keys);
        foreach(var old in rows){
            ChatEvent replacement;
            if(reset||!nextByKey.TryGetValue(old.Key,out replacement)||old.Body!=replacement.Body||
                old.State!=replacement.State||old.Stamp!=replacement.Stamp||old.Outgoing!=replacement.Outgoing){
                measured.Remove(old.Key);RemoveCard(old.Key);
            }
        }
        rows=next;first=-1;LayoutOffsets();
        int index=anchorKey==null?-1:rows.FindIndex(r=>r.Key==anchorKey);
        SetRange(follow?End:index<0?Offset:offsets[index]+delta);
        Realize(); Invalidate();
    }
    void RemoveCard(string key) {
        Control card;
        if(!live.TryGetValue(key,out card))return;
        live.Remove(key);
        var bubble=card as PlainBubble;
        if(bubble!=null&&spare.Count<20){bubble.Visible=false;spare.Push(bubble);}
        else if(card is MessageCard&&((MessageCard)card).CanReuse&&spareLinks.Count<12){
            card.Visible=false;spareLinks.Push((MessageCard)card);
        }else if(card is FileCard&&spareFiles.Count<12){card.Visible=false;spareFiles.Push((FileCard)card);}
        else card.Dispose();
    }
    void Realize() {
        if(updating||contentWidth<1)return;
        updating=true;
        try {
            if(rows.Count==0){strip.Visible=false;return;}
            int visible=IndexAt(Offset),bottom=IndexAt(Offset+Height);
            if(first>=0&&visible>=first&&bottom<=last){strip.Top=offsets[first]-Offset;return;}
            bool follow=!library&&AtBottom;
            int delta=Offset-offsets[visible];
            first=Math.Max(0,visible-4);last=Math.Min(rows.Count-1,bottom+4);
            var needed=new HashSet<string>();
            for(int i=first;i<=last;i++)needed.Add(rows[i].Key);
            strip.SuspendLayout();
            try{
                foreach(string key in live.Keys.Where(k=>!needed.Contains(k)).ToArray())RemoveCard(key);
                int width=BubbleWidth(contentWidth);
                for(int i=first;i<=last;i++){
                    var r=rows[i];Control card;
                    if(!live.TryGetValue(r.Key,out card)){
                        if(PlainBubble.Supports(r))card=spare.Count==0?new PlainBubble(messageAction):spare.Pop();
                        else if(r.File==null){
                            if(spareLinks.Count>0&&MessageCard.Reusable(r)){
                                var reused=spareLinks.Pop();reused.Rebind(r);card=reused;
                            }else card=new MessageCard(r,messageAction);
                        }else{
                            FileCard attachment;
                            if(spareFiles.Count>0){attachment=spareFiles.Pop();attachment.Update(r.File);}
                            else{
                                attachment=new FileCard(r.File,false,fileAction);
                                if(library)attachment.Selected.CheckedChanged+=(s,e)=>{
                                    string key="file:"+attachment.Item.Key;
                                    if(attachment.Selected.Checked)checkedFiles.Add(key);else checkedFiles.Remove(key);
                                };
                            }
                            attachment.Selected.Visible=library;
                            attachment.Selected.Checked=checkedFiles.Contains(r.Key);
                            card=attachment;
                        }
                        live.Add(r.Key,card);
                        if(card.Parent==null){strip.Controls.Add(card);registerDrop(card);}
                        card.Visible=true;
                    }
                    card.Tag=i;
                    var file=card as FileCard;
                    if(file!=null)file.Update(r.File);
                    var msg=card as MessageCard;
                    var bubble=card as PlainBubble;
                    if(bubble!=null)bubble.Bind(r,width);
                    else card.Width=library?contentWidth:msg==null?Math.Min(width,470):msg.PreferredBubbleWidth(width);
                    measured[r.Key]=card.Height;
                }
                LayoutOffsets();SetRange(follow?End:offsets[visible]+delta);
                strip.SetBounds(18,offsets[first]-Offset,contentWidth,offsets[last+1]-offsets[first]);
                for(int i=first;i<=last;i++){
                    Control card=live[rows[i].Key];
                    card.Location=new Point(rows[i].Outgoing?contentWidth-card.Width:0,offsets[i]-offsets[first]+(dateStarts[i]?30:0));
                }
                strip.Visible=true;strip.Invalidate();
            }finally{strip.ResumeLayout(false);}
        }finally{updating=false;}
    }
    void PaintDates(object sender,PaintEventArgs e) {
        if(first<0||last>=rows.Count||library)return;
        for(int i=first;i<=last;i++){
            if(!dateStarts[i])continue;
            var local=rows[i].Time.ToLocalTime();
            string text=local.Date==DateTime.Today?"Сегодня":local.ToString("d MMMM yyyy");
            int labelWidth=TextRenderer.MeasureText(text,Theme.Small).Width+24;
            int center=contentWidth/2, y=offsets[i]-offsets[first]+11;
            using(var pen=new Pen(Color.FromArgb(227,224,217))){
                e.Graphics.DrawLine(pen,12,y,Math.Max(12,center-labelWidth/2),y);
                e.Graphics.DrawLine(pen,Math.Min(contentWidth-12,center+labelWidth/2),y,contentWidth-12,y);
            }
            TextRenderer.DrawText(e.Graphics,text,Theme.Small,new Rectangle(center-labelWidth/2,y-10,labelWidth,20),
                Theme.Muted,TextFormatFlags.HorizontalCenter|TextFormatFlags.VerticalCenter);
        }
    }
    public string EmptyText="Выберите контакт слева";
    protected override void OnPaint(PaintEventArgs e) {
        base.OnPaint(e);
        if(rows.Count!=0)return;
        int cy=Height/2;
        Theme.DrawSignal(e.Graphics,new Rectangle((Width-52)/2,cy-58,52,52));
        TextRenderer.DrawText(e.Graphics,EmptyText,Theme.Heading,new Rectangle(8,cy+3,Width-16,52),Theme.Muted,TextFormatFlags.HorizontalCenter|TextFormatFlags.WordBreak);
    }
}
