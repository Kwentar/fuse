using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

// Most messages only need text and one copy action. These reusable controls have
// no child windows. Rich messages keep native links, selection and retry actions.
sealed class PlainBubble : Control {
    readonly Action<string,string,string> action;
    readonly ContextMenuStrip menu;
    ChatEvent current;
    string footer;
    Rectangle copyBounds;
    Point dragOrigin;
    public static bool Supports(ChatEvent row) {
        return row.File==null && row.Body.Length<2000 && row.Body.IndexOf("http",StringComparison.OrdinalIgnoreCase)<0 &&
            !row.Body.StartsWith(RelayShare.Marker,StringComparison.Ordinal) && (!row.Outgoing||row.State=="delivered") &&
            row.Body.Split('\n').Length<=12;
    }
    const TextFormatFlags TextFlags=TextFormatFlags.WordBreak|TextFormatFlags.NoPrefix|TextFormatFlags.TextBoxControl;
    public PlainBubble(Action<string,string,string> handler) {
        action=handler;DoubleBuffered=true;TabStop=true;Font=Theme.Body;
        AccessibleRole=AccessibleRole.PushButton;AccessibleDefaultActionDescription="Скопировать сообщение";
        menu=new ContextMenuStrip();
        menu.Items.Add("Скопировать",null,(s,e)=>Act("copy"));
        menu.Items.Add("Удалить на этом устройстве…",null,(s,e)=>Act("delete"));
        ContextMenuStrip=menu;
    }
    void Act(string verb){if(current!=null)action(verb,current.Body,current.MessageID);}
    public void Bind(ChatEvent row,int maxWidth) {
        if(current!=null&&current.Key==row.Key&&current.Stamp==row.Stamp&&current.Body==row.Body&&current.State==row.State&&
            current.Outgoing==row.Outgoing&&MaximumSize.Width==maxWidth)return;
        TextSelection.Close(this);
        current=row;
        footer=row.Time.ToLocalTime().ToString("dd MMM  ·  HH:mm")+(row.Outgoing?"   ✓ "+Display.State(row.State):"");
        AccessibleName=row.Body+" · "+footer+". Скопировать";
        var size=TextRenderer.MeasureText(row.Body,Font,new Size(maxWidth-34,Int32.MaxValue),TextFlags);
        int footerWidth=TextRenderer.MeasureText(footer,Theme.Small).Width+62;
        int width=Math.Min(maxWidth,Math.Max(size.Width+34,footerWidth));
        MaximumSize=new Size(maxWidth,0);Size=new Size(width,Math.Max(Font.Height+3,size.Height)+47);
        copyBounds=new Rectangle(Width-42,Height-31,32,28);Invalidate();
    }
    protected override void OnPaint(PaintEventArgs e) {
        if(current==null)return;
        var g=e.Graphics;g.Clear(Theme.Canvas);g.SmoothingMode=SmoothingMode.AntiAlias;
        using(var shape=Theme.Rounded(new Rectangle(0,0,Width-1,Height-1),13))
        using(var brush=new SolidBrush(current.Outgoing?Theme.Sent:Color.White))
        using(var pen=new Pen(Color.FromArgb(230,226,219))){
            g.FillPath(brush,shape);g.DrawPath(pen,shape);
        }
        TextRenderer.DrawText(g,current.Body,Font,new Rectangle(15,10,Width-30,Height-40),Theme.Ink,TextFlags);
        TextRenderer.DrawText(g,footer,Theme.Small,new Rectangle(15,Height-31,Width-60,28),Theme.Muted,
            TextFormatFlags.VerticalCenter|TextFormatFlags.EndEllipsis|TextFormatFlags.NoPrefix);
        TextRenderer.DrawText(g,"\uE8C8",Theme.Glyph,copyBounds,Theme.Muted,TextFormatFlags.HorizontalCenter|TextFormatFlags.VerticalCenter);
        if(Focused&&ShowFocusCues)ControlPaint.DrawFocusRectangle(g,copyBounds);
    }
    protected override void OnMouseDown(MouseEventArgs e){dragOrigin=e.Location;base.OnMouseDown(e);}
    protected override void OnMouseMove(MouseEventArgs e){
        var area=new Rectangle(15,10,Width-30,Height-40);
        Cursor=copyBounds.Contains(e.Location)?Cursors.Hand:area.Contains(e.Location)?Cursors.IBeam:Cursors.Default;
        if(e.Button==MouseButtons.Left&&area.Contains(dragOrigin)&&Math.Abs(e.X-dragOrigin.X)+Math.Abs(e.Y-dragOrigin.Y)>5){
            TextSelection.Begin(this,area,current.Body,current.Outgoing?Theme.Sent:Color.White,
                new Point(dragOrigin.X-area.X,dragOrigin.Y-area.Y),new Point(e.X-area.X,e.Y-area.Y));
        }
        base.OnMouseMove(e);
    }
    protected override void OnMouseUp(MouseEventArgs e){base.OnMouseUp(e);if(e.Button==MouseButtons.Left&&copyBounds.Contains(e.Location))Act("copy");}
    protected override void OnKeyDown(KeyEventArgs e){
        if(e.KeyCode==Keys.Enter||e.KeyCode==Keys.Space||e.KeyData==(Keys.Control|Keys.C)){Act("copy");e.Handled=true;}
        else base.OnKeyDown(e);
    }
    protected override AccessibleObject CreateAccessibilityInstance(){return new CopyAccessibility(this);}
    sealed class CopyAccessibility : ControlAccessibleObject {
        readonly PlainBubble bubble;
        public CopyAccessibility(PlainBubble owner):base(owner){bubble=owner;}
        public override void DoDefaultAction(){bubble.Act("copy");}
    }
    protected override void Dispose(bool disposing){if(disposing)menu.Dispose();base.Dispose(disposing);}
}
