using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

sealed class SurfaceButton : Button {
    bool hover,pressed;
    public SurfaceButton(){SetStyle(ControlStyles.UserPaint|ControlStyles.OptimizedDoubleBuffer,true);}
    protected override void OnMouseEnter(EventArgs e){hover=true;Invalidate();base.OnMouseEnter(e);}
    protected override void OnMouseLeave(EventArgs e){hover=false;pressed=false;Invalidate();base.OnMouseLeave(e);}
    protected override void OnMouseDown(MouseEventArgs e){pressed=true;Invalidate();base.OnMouseDown(e);}
    protected override void OnMouseUp(MouseEventArgs e){pressed=false;Invalidate();base.OnMouseUp(e);}
    protected override void OnPaint(PaintEventArgs e) {
        var g=e.Graphics;g.SmoothingMode=SmoothingMode.AntiAlias;
        Color surrounding=Parent==null?SystemColors.Control:Parent.BackColor;
        g.Clear(surrounding);
        Color fill=pressed?ControlPaint.Dark(BackColor,.08f):hover?ControlPaint.Dark(BackColor,.03f):BackColor;
        if(!Enabled)fill=surrounding;
        if(ClientSize.Width>2&&ClientSize.Height>2)
            using(var shape=Theme.Rounded(new Rectangle(0,0,Width-1,Height-1),8))
            using(var brush=new SolidBrush(fill))g.FillPath(brush,shape);
        TextRenderer.DrawText(g,Text,Font,ClientRectangle,Enabled?ForeColor:SystemColors.GrayText,
            TextFormatFlags.HorizontalCenter|TextFormatFlags.VerticalCenter|TextFormatFlags.SingleLine|TextFormatFlags.EndEllipsis);
        if(Focused&&ShowFocusCues)ControlPaint.DrawFocusRectangle(g,Rectangle.Inflate(ClientRectangle,-4,-4));
    }
}

// A multiline Windows edit does not support EM_SETCUEBANNER.
sealed class MessageInput : TextBox {
    protected override void WndProc(ref Message m) {
        base.WndProc(ref m);
        const int Paint=15,PrintClient=0x318;
        if((m.Msg!=Paint&&m.Msg!=PrintClient)||TextLength!=0)return;
        using(var g=m.Msg==PrintClient&&m.WParam!=IntPtr.Zero?Graphics.FromHdc(m.WParam):CreateGraphics())
            TextRenderer.DrawText(g,"Написать сообщение…",Font,new Rectangle(2,0,Width-4,Height),Theme.Muted,
                TextFormatFlags.Top|TextFormatFlags.Left|TextFormatFlags.NoPadding|TextFormatFlags.NoPrefix);
    }
}


// Allocate a selectable native editor only for the message being drag-selected.
static class TextSelection {
    const string Name="selectionEditor";
    public static void Close(Control card){
        var previous=card.Controls[Name];if(previous!=null)previous.Dispose();
    }
    public static void Begin(Control card,Rectangle area,string text,Color fill,Point origin,Point cursor){
        if(card.Controls.ContainsKey(Name))return;
        var editor=new RichTextBox{Name=Name,Bounds=area,Text=text,Font=Theme.Body,ReadOnly=true,
            BackColor=fill,BorderStyle=BorderStyle.None,DetectUrls=false,ScrollBars=RichTextBoxScrollBars.None,
            AccessibleName="Текст сообщения"};
        card.Controls.Add(editor);editor.BringToFront();editor.Focus();editor.Capture=true;
        int start=editor.GetCharIndexFromPosition(origin);
        Action<Point> select=point=>{int end=editor.GetCharIndexFromPosition(point);editor.Select(Math.Min(start,end),Math.Abs(start-end));};
        select(cursor);
        editor.MouseMove+=(s,e)=>{if(e.Button==MouseButtons.Left)select(e.Location);};
        editor.MouseUp+=(s,e)=>editor.Capture=false;
        editor.LostFocus+=(s,e)=>{if(!editor.IsDisposed&&editor.IsHandleCreated)editor.BeginInvoke((Action)(()=>{if(!editor.Focused)editor.Dispose();}));};
    }
}
