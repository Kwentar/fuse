using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Net;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Forms;

sealed partial class Messenger {
    bool DeployRelay(Form parent) {
        using(var form=new RelayProvision(SaveProvisionedRelay,()=>owner.StartNode(),ProbeRelay,owner.initialized)){form.Icon=Icon;form.ShowDialog(parent);return form.Saved;}
    }
    async Task SaveProvisionedRelay(string address) {
        if(!File.Exists(Path.Combine(data,"config.json")))await Call("init");
        await Call("relay-add",address,"--bootstrap");
    }
}

sealed class RelayProvision : Form {
    readonly TextBox host=new TextBox(),user=new TextBox{Text="root"},password=new TextBox{UseSystemPasswordChar=true},key=new TextBox();
    readonly NumericUpDown sshPort=Port(22),relayPort=Port(4001);
    readonly Label progress;
    readonly TableLayoutPanel fields;
    readonly Button submit,close,copy;
    readonly Func<string,Task> save;
    readonly Func<Task> start;
    readonly Func<string,Task<string>> probe;
    readonly bool networkRunning;
    Process helper;
    bool busy,cancelled;
    string installed;
    public bool Saved {get;private set;}
    static NumericUpDown Port(int value){return new NumericUpDown{Minimum=1,Maximum=65535,Value=value};}
    public RelayProvision(Func<string,Task> save,Func<Task> start,Func<string,Task<string>> probe,bool networkRunning){
        this.save=save;this.start=start;this.probe=probe;this.networkRunning=networkRunning;
        RelayDialog.Setup(this,"Развернуть relay",570,410);
        AutoScroll=true;
        var body=RelayDialog.Column();body.Padding=new Padding(20,16,20,16);Controls.Add(body);
        RelayDialog.Append(body,RelayDialog.LabelFor("Установить relay на свой сервер",Theme.Heading,Theme.Ink));
        var intro=RelayDialog.LabelFor("Для Linux x86_64 с systemd. Для установки нужны права root или sudo.",Theme.Small,Theme.Muted);
        intro.MaximumSize=new Size(470,0);intro.Margin=new Padding(0,3,0,12);RelayDialog.Append(body,intro);
        fields=RelayDialog.Column();RelayDialog.Append(body,fields);
        var server=Pair();Field(server,0,"IP сервера",host);Field(server,1,"Порт SSH",sshPort);RelayDialog.Append(fields,server);
        var login=Pair();Field(login,0,"Пользователь SSH",user);Field(login,1,"Порт relay",relayPort);RelayDialog.Append(fields,login);
        RelayDialog.Append(fields,RelayDialog.LabelFor("Пароль SSH",Theme.Small,Theme.Ink));Prepare(password,"Пароль SSH");RelayDialog.Append(fields,password);
        RelayDialog.Append(fields,RelayDialog.LabelFor("Файл SSH-ключа (необязательно)",Theme.Small,Theme.Ink));
        var browseRow=new TableLayoutPanel{ColumnCount=2,AutoSize=true,Dock=DockStyle.Fill,Margin=Padding.Empty};
        browseRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));browseRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        Prepare(key,"Файл SSH-ключа");browseRow.Controls.Add(key,0,0);
        browseRow.Controls.Add(RelayDialog.ButtonFor("Обзор…",()=>{using(var dialog=new OpenFileDialog{Title="Выберите приватный SSH-ключ"})if(dialog.ShowDialog(this)==DialogResult.OK)key.Text=dialog.FileName;}),1,0);
        RelayDialog.Append(fields,browseRow);
        var hint=RelayDialog.LabelFor("Можно использовать пароль, ключ или Windows SSH-агент.",Theme.Small,Theme.Muted);
        hint.MaximumSize=new Size(470,0);RelayDialog.Append(fields,hint);
        progress=RelayDialog.LabelFor("",Theme.Body,Theme.Ink);progress.MaximumSize=new Size(470,0);progress.Margin=new Padding(0,12,0,4);RelayDialog.Append(body,progress);
        var actions=RelayDialog.Bar();actions.FlowDirection=FlowDirection.RightToLeft;RelayDialog.Append(body,actions);
        submit=RelayDialog.ButtonFor("Установить relay",async()=>await Submit(),true);actions.Controls.Add(submit);AcceptButton=submit;
        close=RelayDialog.ButtonFor("Закрыть",Close);actions.Controls.Add(close);CancelButton=close;
        copy=RelayDialog.ButtonFor("Копировать адрес",()=>{try{Clipboard.SetText(installed);}catch(System.Runtime.InteropServices.ExternalException){progress.Text="Буфер обмена занят.";}});copy.Visible=false;actions.Controls.Add(copy);
        submit.Enabled=false;host.TextChanged+=(s,e)=>ValidateInput();user.TextChanged+=(s,e)=>ValidateInput();
        FormClosing+=(s,e)=>{
            if(!busy)return;e.Cancel=true;
            if(helper!=null&&!helper.HasExited&&MessageBox.Show(this,"Прервать установку? Её можно повторить с теми же параметрами.","Развернуть relay",MessageBoxButtons.YesNo,MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)==DialogResult.Yes){
                cancelled=true;helper.Kill();
            }
        };Shown+=(s,e)=>host.Focus();
    }
    void ValidateInput(){IPAddress ip;submit.Enabled=IPAddress.TryParse(host.Text.Trim(),out ip)&&user.Text.Trim()!="";}
    static TableLayoutPanel Pair(){
        var p=new TableLayoutPanel{ColumnCount=2,RowCount=2,AutoSize=true,Dock=DockStyle.Top,Margin=Padding.Empty};
        p.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,65));p.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,35));return p;
    }
    static void Prepare(Control input,string name){input.Dock=DockStyle.Fill;input.AccessibleName=name;input.Margin=new Padding(0,2,10,8);}
    static void Field(TableLayoutPanel p,int col,string label,Control input){
        p.Controls.Add(RelayDialog.LabelFor(label,Theme.Small,Theme.Ink),col,0);Prepare(input,label);p.Controls.Add(input,col,1);
    }
    async Task Submit(){
        if(busy)return;busy=true;cancelled=false;fields.Enabled=false;submit.Enabled=false;close.Text="Прервать";
        try{
            if(installed==null)installed=await RunInstaller();
            password.Clear();copy.Visible=true;progress.Text="Relay запущен. Добавляем его в Fuse…";
            await save(installed);Saved=true;submit.Visible=false;
            if(!networkRunning){progress.Text="Сервер добавлен. Запускаем сеть…";await start();}
            progress.Text="Relay установлен. Проверяем соединение с Windows…";
            string state;
            try{state=await probe(installed);}catch(Exception){state="unknown";}
            if(state=="unreachable")progress.Text="Relay сохранён, но пока не отвечает. Проверьте входящий TCP-порт "+relayPort.Value+" в правилах сервера и у провайдера.";
            else if(state=="reserved")progress.Text="Relay установлен, добавлен и подключён.";
            else if(state=="available")progress.Text=networkRunning?"Relay доступен. Для подключения нажмите «Перезапустить сеть» в настройках relay.":"Relay доступен. Сеть Fuse запущена.";
            else progress.Text="Relay сохранён. Доступность можно проверить в настройках relay.";
        }catch(Exception e){progress.Text=cancelled?"Установка прервана.":(Saved?"Relay сохранён. Сеть не запустилась. ":installed==null?"":"Relay уже установлен. ")+e.Message;}
        finally{busy=false;close.Text="Закрыть";fields.Enabled=installed==null;if(!Saved){submit.Text=installed==null?"Установить relay":"Повторить добавление";submit.Enabled=true;}}
    }
    async Task<string> RunInstaller(){
        var info=new ProcessStartInfo(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"relay-setup.exe")){
            UseShellExecute=false,CreateNoWindow=true,RedirectStandardInput=true,RedirectStandardOutput=true,StandardOutputEncoding=new UTF8Encoding(false)};
        using(helper=Process.Start(info))
        using(var input=new StreamWriter(helper.StandardInput.BaseStream,new UTF8Encoding(false)){AutoFlush=true}){
            try{
                await input.WriteLineAsync(Data.Serializer().Serialize(new {Host=host.Text.Trim(),User=user.Text.Trim(),Password=password.Text,Key=key.Text.Trim(),SSHPort=(int)sshPort.Value,RelayPort=(int)relayPort.Value}));
                password.Clear();
                string line,result=null,error=null;
                while((line=await helper.StandardOutput.ReadLineAsync())!=null){
                    var ev=Data.Serializer().Deserialize<Dictionary<string,object>>(line);
                    string type=Data.Text(ev,"type"),value=Data.Text(ev,"value");
                    switch(type){
                    case "progress":progress.Text=value;break;
                    case "installed":result=value;break;
                    case "error":error=value;break;
                    case "host_key":
                        var accepted=MessageBox.Show(this,"Первое подключение к "+host.Text.Trim()+". Сверьте отпечаток SSH с данными вашего сервера.\n\n"+value+"\n\nДоверять этому ключу?","Проверка SSH-сервера",MessageBoxButtons.YesNo,MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)==DialogResult.Yes;
                        await input.WriteLineAsync(Data.Serializer().Serialize(new {Value=accepted?"trust":null}));break;
                    case "sudo":case "key_password":
                        await input.WriteLineAsync(Data.Serializer().Serialize(new {Value=ReadSecret(value)}));break;
                    default:throw new IOException("Установщик вернул неизвестный ответ.");
                    }
                }
                await Task.Run(()=>helper.WaitForExit());
                if(helper.ExitCode!=0||String.IsNullOrWhiteSpace(result))throw new IOException(error??"Установщик завершился без адреса relay.");
                return result;
            }finally{if(!helper.HasExited)helper.Kill();helper=null;}
        }
    }
    string ReadSecret(string question){
        using(var prompt=new Form()){
            RelayDialog.Setup(prompt,"Доступ к серверу",460,145);prompt.Icon=Icon;
            var p=RelayDialog.Column();p.Padding=new Padding(14);prompt.Controls.Add(p);
            RelayDialog.Append(p,RelayDialog.LabelFor(question,Theme.Body,Theme.Ink));
            var secret=new TextBox{UseSystemPasswordChar=true,Dock=DockStyle.Top};RelayDialog.Append(p,secret);
            var bar=RelayDialog.Bar();bar.FlowDirection=FlowDirection.RightToLeft;RelayDialog.Append(p,bar);
            var ok=RelayDialog.ButtonFor("Продолжить",()=>prompt.DialogResult=DialogResult.OK,true);
            var cancel=RelayDialog.ButtonFor("Отмена",()=>prompt.DialogResult=DialogResult.Cancel);
            bar.Controls.Add(ok);bar.Controls.Add(cancel);prompt.AcceptButton=ok;prompt.CancelButton=cancel;
            return prompt.ShowDialog(this)==DialogResult.OK?secret.Text:null;
        }
    }
}
