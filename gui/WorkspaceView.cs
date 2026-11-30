using System;
using System.Drawing;
using System.Threading.Tasks;
using System.Windows.Forms;

sealed partial class Messenger {
    Panel queueBar, registration;
    readonly ContextMenuStrip settingsMenu=new ContextMenuStrip(), attachmentsMenu=new ContextMenuStrip(), chatMenu=new ContextMenuStrip();
    readonly ToolTip viewTips=new ToolTip();
    Label profileName;
    Panel contactAvatar;

    static TableLayoutPanel Column(Color color,Padding padding) {
        var panel=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=1,Margin=Padding.Empty,Padding=padding,BackColor=color};
        panel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
        return panel;
    }
    static void Row(TableLayoutPanel grid,Control content,SizeType type,float size) {
        int row=grid.RowStyles.Count;grid.RowCount=row+1;
        grid.RowStyles.Add(new RowStyle(type,size));grid.Controls.Add(content,0,row);
    }
    static Label TextLabel(string text,Font font,Color color) {
        return new Label{Text=text,Font=font,ForeColor=color,Dock=DockStyle.Fill,Margin=Padding.Empty,
            AutoEllipsis=true,TextAlign=ContentAlignment.MiddleLeft};
    }
    Button MenuButton(string glyph,string name,ContextMenuStrip menu) {
        Button b=null;
        b=Theme.Button(glyph,()=>menu.Show(b,new Point(0,b.Height)));
        b.AccessibleName=name;b.Font=Theme.Glyph;viewTips.SetToolTip(b,name);return b;
    }
    void MenuAction(ContextMenuStrip menu,string text,Func<Task> action) {
        menu.Items.Add(text,null,async(s,e)=>await Run(action));
    }
    Panel RailHeading(string text,Button button) {
        var header=new Panel{Dock=DockStyle.Fill,Margin=Padding.Empty,Padding=new Padding(4,0,2,0)};
        header.Controls.Add(TextLabel(text,Theme.Heading,Theme.RailText));
        button.Dock=DockStyle.Right;button.BackColor=Theme.Rail;button.ForeColor=Theme.Signal;header.Controls.Add(button);
        return header;
    }
    void BuildWorkspace() {
        Icon=Icon.ExtractAssociatedIcon(Application.ExecutablePath);
        Text="Fuse";Font=Theme.Body;ForeColor=Theme.Ink;BackColor=Theme.Canvas;AutoScaleMode=AutoScaleMode.Dpi;
        MinimumSize=new Size(850,630);Size=new Size(1160,790);StartPosition=FormStartPosition.CenterScreen;
        var root=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=2,RowCount=1,Margin=Padding.Empty};
        root.RowStyles.Add(new RowStyle(SizeType.Percent,100));
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute,264));root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
        Controls.Add(root);
        var rail=Column(Theme.Rail,new Padding(14,10,14,12));root.Controls.Add(rail,0,0);
        var brand=new Panel{Dock=DockStyle.Fill,Margin=Padding.Empty};
        brand.Paint+=(s,e)=>Theme.DrawSignal(e.Graphics,new Rectangle(1,(brand.Height-42)/2,42,42));
        var wordmark=TextLabel("Fuse",new Font("Segoe UI Semibold",21),Color.White);
        wordmark.Dock=DockStyle.None;wordmark.SetBounds(48,0,110,59);brand.Controls.Add(wordmark);
        var options=MenuButton("\uE713","Настройки",settingsMenu);options.Dock=DockStyle.Right;
        options.BackColor=Theme.Rail;options.ForeColor=Theme.RailText;brand.Controls.Add(options);
        MenuAction(settingsMenu,"Настройки relay…",ManageRelays);
        MenuAction(settingsMenu,"Папка приёма…",ChooseDownloadDir);
        settingsMenu.Items.Add("Копировать мой Peer ID",null,(s,e)=>Safe(()=>{if(identity.Tag!=null){Clipboard.SetText((string)identity.Tag);Notify("Peer ID скопирован");}}));
        MenuAction(settingsMenu,"Развернуть relay на сервере…",()=>Task.FromResult(DeployRelay(this)));
        settingsMenu.Opening+=(s,e)=>{settingsMenu.Items[1].Enabled=initialized;settingsMenu.Items[1].ToolTipText=downloadDir;settingsMenu.Items[2].Enabled=identity.Tag!=null;};
        Row(rail,brand,SizeType.Absolute,62);
        var add=ActionButton("+",AddContact);add.Font=Theme.Heading;add.AccessibleName="Добавить контакт";viewTips.SetToolTip(add,"Добавить контакт");
        Row(rail,RailHeading("Контакты",add),SizeType.Absolute,37);
        contacts.Dock=DockStyle.Fill;contacts.Margin=Padding.Empty;contacts.BorderStyle=BorderStyle.None;
        contacts.DrawMode=DrawMode.OwnerDrawFixed;contacts.ItemHeight=46;contacts.BackColor=Theme.Rail;contacts.DrawItem+=DrawContact;contacts.IntegralHeight=false;
        Row(rail,contacts,SizeType.Percent,50);
        var all=ActionButton("Все  ›",()=>{ShowFiles();return Task.FromResult(0);});
        Row(rail,RailHeading("Последние файлы",all),SizeType.Absolute,40);
        recent.BackColor=Theme.Rail;recent.Padding=new Padding(0,4,0,0);recent.Margin=Padding.Empty;
        Row(rail,recent,SizeType.Percent,50);
        registration=Theme.Flow();account.Text="Мой профиль";account.Width=110;account.Font=Theme.Small;
        register=ActionButton("Создать ID",Register);registration.Controls.Add(account);registration.Controls.Add(register);
        Row(rail,registration,SizeType.AutoSize,0);
        profileName=TextLabel("Профиль",Theme.Heading,Theme.RailText);
        var profile=new Panel{Dock=DockStyle.Fill,Margin=new Padding(4,4,4,0)};
        profile.Controls.Add(profileName);identity=TextLabel("Скопировать мой ID",Theme.Small,Color.Silver);
        identity.Dock=DockStyle.Bottom;identity.Height=21;identity.Cursor=Cursors.Hand;
        identity.Click+=(s,e)=>Safe(()=>{if(identity.Tag!=null){Clipboard.SetText((string)identity.Tag);Notify("Мой ID скопирован");}});
        profile.Controls.Add(identity);Row(rail,profile,SizeType.Absolute,49);
        profile.Visible=false;registration.Visible=!System.IO.File.Exists(System.IO.Path.Combine(data,"identity.key"));

        var main=Column(Theme.Canvas,Padding.Empty);root.Controls.Add(main,1,0);
        var header=new Panel{Dock=DockStyle.Fill,BackColor=Color.White,Margin=Padding.Empty,Padding=new Padding(18,8,14,8)};
        var more=MenuButton("\uE712","Действия чата",chatMenu);more.Dock=DockStyle.Right;more.BackColor=Color.White;
        MenuAction(chatMenu,"Показать более ранние сообщения",async()=>{historyLimit=Math.Min(2000,historyLimit+200);await RefreshChat();});
        MenuAction(chatMenu,"Поделиться relay…",ShareRelays);
        MenuAction(chatMenu,"Подключиться по адресу в локальной сети…",ConnectLAN);
        chatMenu.Opening+=(s,e)=>{foreach(ToolStripItem entry in chatMenu.Items)entry.Enabled=peer!="";};
        contactAvatar=new Panel{Dock=DockStyle.Left,Width=58,Margin=Padding.Empty};
        contactAvatar.Paint+=(s,e)=>{if(peer=="")Theme.DrawSignal(e.Graphics,new Rectangle(2,4,40,40));else Theme.Avatar(e.Graphics,new Rectangle(0,4,44,44),title.Text);};
        var headings=new Panel{Dock=DockStyle.Fill};
        title=TextLabel("Сообщения",new Font("Segoe UI Semibold",16),Theme.Ink);
        var connection=Theme.Flow();connection.Dock=DockStyle.Bottom;connection.Height=24;connection.AutoSize=false;
        foreach(Label label in new[]{network,route,rates}){label.Font=Theme.Small;label.ForeColor=Theme.Muted;connection.Controls.Add(label);}
        headings.Controls.Add(title);headings.Controls.Add(connection);header.Controls.Add(headings);header.Controls.Add(more);header.Controls.Add(contactAvatar);
        Row(main,header,SizeType.Absolute,72);
        timeline=new ConversationView(MessageAction,FileAction,InstallDrop);
        if(registration.Visible)timeline.EmptyText="Введите имя профиля и нажмите «Создать ID»";
        Row(main,timeline,SizeType.Percent,100);
        queueBar=Theme.Flow();queueBar.Padding=new Padding(16,4,8,4);queueBar.BackColor=Color.FromArgb(251,235,215);
        queueBar.Controls.Add(batch);queueBar.Controls.Add(ActionButton("Пауза",()=>BatchAction("pause")));
        queueBar.Controls.Add(ActionButton("Продолжить",()=>BatchAction("resume")));queueBar.Controls.Add(ActionButton("Отменить пачку",()=>BatchAction("cancel")));
        queueBar.Visible=false;Row(main,queueBar,SizeType.AutoSize,0);

        var compose=new TableLayoutPanel{Dock=DockStyle.Fill,BackColor=Color.White,ColumnCount=3,RowCount=1,
            Padding=new Padding(10,10,10,10),Margin=new Padding(18,6,18,14)};
        compose.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute,46));compose.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
        compose.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));compose.RowStyles.Add(new RowStyle(SizeType.Percent,100));
        var attach=MenuButton("\uE723","Прикрепить",attachmentsMenu);attach.Dock=DockStyle.Fill;attach.BackColor=Color.White;
        MenuAction(attachmentsMenu,"Выбрать файлы…",PickFiles);MenuAction(attachmentsMenu,"Выбрать папку…",PickFolder);
        var inputHost=new Panel{Dock=DockStyle.Fill,Margin=new Padding(8,4,8,2)};
        input.Multiline=true;input.AcceptsReturn=true;input.BorderStyle=BorderStyle.None;input.Font=Theme.Body;input.Dock=DockStyle.Fill;
        input.AccessibleName="Сообщение";inputHost.Controls.Add(input);
        sendButton=ActionButton("Отправить",()=>SendText(null));sendButton.Font=Theme.Heading;sendButton.ForeColor=Color.White;
        sendButton.BackColor=Theme.Accent;sendButton.Anchor=AnchorStyles.Right|AnchorStyles.Top;sendButton.Padding=new Padding(12,5,12,5);
        compose.Controls.Add(attach,0,0);compose.Controls.Add(inputHost,1,0);compose.Controls.Add(sendButton,2,0);
        compose.Paint+=(s,e)=>{using(var pen=new Pen(Color.FromArgb(221,218,212)))using(var shape=Theme.Rounded(new Rectangle(0,0,compose.Width-1,compose.Height-1),10))e.Graphics.DrawPath(pen,shape);};
        Row(main,compose,SizeType.Absolute,84);
        notice.AutoSize=true;notice.Font=Theme.Small;notice.Margin=new Padding(20,0,16,6);notice.Visible=false;
        notice.TextChanged+=(s,e)=>notice.Visible=notice.Text.Length!=0;Row(main,notice,SizeType.AutoSize,0);
        Disposed+=(s,e)=>{settingsMenu.Dispose();attachmentsMenu.Dispose();chatMenu.Dispose();viewTips.Dispose();};
    }
    void ShowProfile() {
        registration.Visible=false;profileName.Text=account.Text;profileName.Parent.Visible=true;
        identity.Text="Скопировать мой ID";
    }
}
