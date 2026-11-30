using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;

sealed partial class Messenger {
    async Task ConnectLAN() {
        if(!NeedContact())return;
        string target=peer;
        using(var dialog=new Form{Text="Подключение к "+contacts.SelectedItem,ClientSize=new Size(460,140),
            Font=Font,StartPosition=FormStartPosition.CenterParent,FormBorderStyle=FormBorderStyle.FixedDialog,MaximizeBox=false,MinimizeBox=false}) {
            var label=new Label{Text="Локальный IP и TCP-порт Fuse на устройстве контакта",AutoSize=true,Left=16,Top=14};
            var address=new TextBox{Left=16,Top=42,Width=428,AccessibleName="IP:порт"};
            var ok=new Button{Text="Подключиться",Left=192,Top=93,Width=142,DialogResult=DialogResult.OK};
            var cancel=new Button{Text="Отмена",Left=344,Top=93,Width=100,DialogResult=DialogResult.Cancel};
            dialog.Controls.AddRange(new Control[]{label,address,ok,cancel});dialog.AcceptButton=ok;dialog.CancelButton=cancel;
            if(dialog.ShowDialog(this)!=DialogResult.OK)return;
            Notify("Проверяем соединение с контактом…");
            try { await Call("connect-lan",target,address.Text.Trim()); }
            catch(IOException ex) {
                if(ex.Message.Contains("INVALID_LAN_ADDRESS"))throw new IOException("Введите локальный IP и порт через двоеточие. Устройства должны быть в одной подсети.");
                if(ex.Message.Contains("LAN_CONNECT_FAILED"))throw new IOException("Контакт не ответил с ожидаемым Peer ID. Проверьте адрес и текущий TCP-порт Fuse.");
                if(ex.Message.Contains("LAN_ROUTE_NOT_CONFIRMED"))throw new IOException("Fuse не подтвердил локальный маршрут. Проверьте, что ваш Peer ID добавлен в контакты на другом устройстве и там включён LAN-поиск.");
                throw;
            }
            if(peer==target)Notify("Контакт подключён по локальной сети");
            await Poll();
        }
    }
    async Task PickFiles(){if(!NeedContact())return;using(var dialog=new OpenFileDialog{Multiselect=true,Title="Добавить файлы"})if(dialog.ShowDialog(this)==DialogResult.OK)await QueueFiles(dialog.FileNames);}
    async Task PickFolder(){if(!NeedContact())return;using(var dialog=new FolderBrowserDialog{Description="Вложенные файлы будут отправлены отдельно, без структуры папок"})if(dialog.ShowDialog(this)==DialogResult.OK)await QueueFiles(new[]{dialog.SelectedPath});}
    async Task QueueFiles(string[] selection){
        if(!NeedContact())return;if(Queue==null)throw new IOException("Основная очередь недоступна");if(scanning){Failure("Дождитесь завершения добавления файлов");return;}
        string target=peer;scanning=true;Notify("Собираем файлы…");var errors=new List<string>();
        try {
            var paths=await Task.Run(()=>{var found=new HashSet<string>(StringComparer.OrdinalIgnoreCase);var pending=new Stack<string>(selection);
                while(pending.Count>0){string path=pending.Pop();try{if((File.GetAttributes(path)&FileAttributes.ReparsePoint)!=0){errors.Add(Path.GetFileName(path)+": ссылка пропущена");continue;}if(File.Exists(path))found.Add(Path.GetFullPath(path));else if(Directory.Exists(path))foreach(string child in Directory.EnumerateFileSystemEntries(path))pending.Push(child);}catch(Exception e){errors.Add(Path.GetFileName(path)+": "+e.Message);}}
                return found.OrderBy(x=>x,StringComparer.OrdinalIgnoreCase).ToArray();});
            Queue.Stage(target,paths,files);files=Queue.Merge(files.Where(x=>!x.Staged).ToList());RenderFiles();forceBottom=true;await RefreshChat();owner.KickQueue();
            if(errors.Count>0)Failure("Пропущено: "+errors.Count+". "+String.Join("; ",errors.Take(3)));else Notify("В очередь добавлено: "+paths.Length);
        }finally{scanning=false;}
    }
    async void KickQueue(){
        if(owner!=this||queueBusy||Queue==null||closing||restarting)return;queueBusy=true;
        try {
            // Durable intentions also cover a crash after IPC but before Save().
            foreach(var item in Queue.Items.Where(x=>x.PendingAction!=""&&x.PendingAction!=null).ToList()) {
                var record=files.FirstOrDefault(x=>x.ID==item.ID&&!x.Staged&&x.Direction=="out");
                if(item.Hidden||record!=null)try {
                    string action=item.PendingAction;
                    if(item.Hidden)await Call("delete-file",item.ID);
                    else if(!record.Terminal)await Call(action+"-file",item.ID);
                    Queue.Change(item.ID,x=>{if(x.PendingAction==action)x.PendingAction="";});
                }catch(Exception e){if(item.Hidden&&e.Message.Contains("FILE_NOT_FOUND"))Queue.Change(item.ID,x=>x.PendingAction="");else Failure(e.Message);}
            }
            while(!closing&&!restarting) {
                var next=Queue.Items.FirstOrDefault(x=>!x.Submitted&&!x.Cancelled&&!x.Paused&&x.Error=="");if(next==null)break;
                try {
                    // The previous process may have submitted successfully before it crashed.
                    // Reconcile first: the original can have moved since the core accepted it.
                    if(!files.Any(x=>!x.Staged&&x.Direction=="out"&&x.ID==next.ID)) {
                        var result=await core.Call(null,"--","queue-file",next.Peer,next.Path,next.ID);
                        if(!result.Rows.Any(x=>Data.Text(x,"file_id")==next.ID)){result.Checked();throw new IOException("IPC_RESULT_UNKNOWN");}
                    }
                    var latest=Queue.Items.First(x=>x.ID==next.ID);
                    if(latest.Hidden)await Call("delete-file",latest.ID);else if(latest.Cancelled)await Call("cancel-file",latest.ID);else if(latest.Paused)await Call("pause-file",latest.ID);
                    Queue.Change(next.ID,x=>x.Submitted=true);
                }catch(Exception e){
                    if(e.Message.Contains("IPC_RESULT_UNKNOWN")||e.Message.Contains("NODE_NOT_RUNNING")){Failure("Связь с ядром прервана. Очередь будет сверена по сохранённым ID.");break;}
                    Queue.Change(next.ID,x=>x.Error=e.Message);Failure(e.Message);
                }
                await Task.Yield();
            }
        }catch(Exception e){Failure(e.Message);}finally{queueBusy=false;}
    }
    async Task ChangeFile(string action,Transfer item){
        if(item.Direction!="out"||item.Terminal)return;
        var staged=Queue==null?null:Queue.Items.FirstOrDefault(x=>x.ID==item.ID);
        if(staged!=null)Queue.Change(item.ID,x=>{x.PendingAction=action;if(action=="cancel")x.Cancelled=true;else{x.Paused=action=="pause";if(action=="resume")x.Error="";}});
        if(!item.Staged){await Call(action+"-file",item.ID);if(staged!=null)Queue.Change(item.ID,x=>{if(x.PendingAction==action)x.PendingAction="";});}
        owner.KickQueue();
    }
    async Task BatchAction(string action){if(Queue==null)return;await ChangeFiles(action,Queue.CurrentBatch(files,peer));}
    async Task SelectedFilesAction(string action){if(fullFiles==null)return;var selected=fullFiles.SelectedFiles.ToList();if(selected.Count==0){Notify("Выберите файлы флажками");return;}await ChangeFiles(action,selected);}
    async Task ChangeFiles(string action,IEnumerable<Transfer> selection){
        var rows=selection.Where(x=>x.Direction=="out"&&!x.Terminal).ToList();
        if(action=="cancel"&&rows.Count>0&&MessageBox.Show(this,"Отменить передач: "+rows.Count+"? Исходные файлы сохранятся.","Отмена пачки",MessageBoxButtons.OKCancel)!=DialogResult.OK)return;
        var errors=new List<string>();foreach(var item in rows)try{await ChangeFile(action,item);}catch(Exception e){errors.Add(item.Name+": "+e.Message);}
        await Poll();if(errors.Count>0)Failure(String.Join("; ",errors.Take(3)));else Notify("Очередь обновлена");
    }
    void FileAction(string action,Transfer item){var ignored=Run(async()=>{
        switch(action){
            case "open":RequireFile(item);Process.Start(new ProcessStartInfo(item.LocalPath){UseShellExecute=true});break;
            case "copy":RequireFile(item);var paths=new StringCollection();paths.Add(item.LocalPath);Clipboard.SetFileDropList(paths);Notify("Файл скопирован для вставки в Проводнике");break;
            case "reveal":RequireFile(item);Process.Start(new ProcessStartInfo("explorer.exe","/select,"+CoreClient.Quote(item.LocalPath)){UseShellExecute=true});break;
            case "delete":await DeleteFile(item);break;
            default:await ChangeFile(action,item);await Poll();break;
        }
    });}
    static void RequireFile(Transfer item){if(!item.Available)throw new IOException("Файл ещё не готов, удалён или перемещён.");}
    async Task DeleteFile(Transfer item){
        using(var dialog=new Form{Text="Удалить на этом устройстве",ClientSize=new Size(520,225),Font=Font,StartPosition=FormStartPosition.CenterParent,FormBorderStyle=FormBorderStyle.FixedDialog,MaximizeBox=false,MinimizeBox=false}){
            var description=new Label{Text="Скрыть «"+item.Name+"» из чата и списка файлов? У собеседника копия останется.",Left=16,Top=15,Width=485,Height=54};
            var remove=new CheckBox{Text="Удалить также локальный файл",Checked=true,Left=16,Top=80,Width=470};
            var warning=new Label{Text=item.Direction=="out"?"Внимание: у исходящего файла будет удалён ваш оригинал.":"Будут удалены локальная копия и экспортированный файл.",Left=16,Top=113,Width=485,Height=48,ForeColor=Color.FromArgb(170,43,28)};
            if(item.Staged){remove.Checked=false;remove.Enabled=false;warning.Text="Для ещё не переданного в ядро файла отменяется только очередь; исходник сохраняется.";}
            var yes=new Button{Text="Удалить",DialogResult=DialogResult.OK,Left=280,Top=177,Width=100};var no=new Button{Text="Отмена",DialogResult=DialogResult.Cancel,Left=394,Top=177,Width=100};dialog.Controls.AddRange(new Control[]{description,remove,warning,yes,no});dialog.CancelButton=no;
            if(dialog.ShowDialog(this)!=DialogResult.OK)return;
            if(item.Staged){Queue.Change(item.ID,x=>{x.Cancelled=true;x.Hidden=true;x.PendingAction="cancel";});owner.KickQueue();}
            else {var staged=Queue==null?null:Queue.Items.FirstOrDefault(x=>x.ID==item.ID);if(staged!=null)Queue.Change(item.ID,x=>{x.Submitted=true;x.Cancelled=true;});await Call(remove.Checked?new[]{"delete-file",item.ID,"--delete-local"}:new[]{"delete-file",item.ID});}
            await Poll();
        }
    }
    async Task ImportRelays(string[] addresses){
        if(addresses.Length==0)return;if(!initialized)throw new IOException("Сначала подключите профиль");
        using(var dialog=new Form{Text="Добавить relay",ClientSize=new Size(620,325),StartPosition=FormStartPosition.CenterParent,Font=Font}){
            var list=new TextBox{Multiline=true,ReadOnly=true,ScrollBars=ScrollBars.Both,WordWrap=false,Left=16,Top=40,Width=585,Height=150,Text=String.Join(Environment.NewLine,addresses)};
            var useBootstrap=new CheckBox{Text="Использовать также как bootstrap",Checked=true,Left=16,Top=203,Width=570};
            var caption=new Label{Text="Добавление адресов из чата — только после вашего подтверждения.",Left=16,Top=12,Width=585,Height=24};
            var ok=new Button{Text="Добавить",DialogResult=DialogResult.OK,Left=350,Top=266,Width=120};var cancel=new Button{Text="Отмена",DialogResult=DialogResult.Cancel,Left=482,Top=266,Width=120};dialog.Controls.AddRange(new Control[]{caption,list,useBootstrap,ok,cancel});dialog.CancelButton=cancel;
            if(dialog.ShowDialog(this)!=DialogResult.OK)return;
            foreach(string address in addresses)await Call(useBootstrap.Checked?new[]{"relay-add",address,"--bootstrap"}:new[]{"relay-add",address});
            Notify("Relay сохранены. Перезапустите сеть в настройках Relay.");
        }
    }
    async Task ShareRelays(){
        if(!NeedContact())return;var addresses=(await Call("relays")).Select(x=>Data.Text(x,"address")).ToArray();
        if(addresses.Length==0){Notify("Сначала добавьте relay в настройках");return;}
        using(var dialog=new Form{Text="Отправить relay в текущий чат",ClientSize=new Size(650,310),StartPosition=FormStartPosition.CenterParent,Font=Font}){
            var list=new CheckedListBox{Left=16,Top=16,Width=615,Height=220,CheckOnClick=true,HorizontalScrollbar=true};foreach(var address in addresses)list.Items.Add(address,true);
            var ok=new Button{Text="Отправить выбранные",DialogResult=DialogResult.OK,Left=405,Top=255,Width=225};var select=Theme.Button("Выбрать все",()=>{for(int i=0;i<list.Items.Count;i++)list.SetItemChecked(i,true);});select.SetBounds(16,255,150,32);dialog.Controls.AddRange(new Control[]{list,ok,select});
            if(dialog.ShowDialog(this)!=DialogResult.OK)return;var selected=list.CheckedItems.Cast<string>().ToArray();if(selected.Length>0)await SendText(RelayShare.Format(selected));
        }
    }
    async Task ManageRelays(){
        if(!initialized){Failure("Сначала создайте профиль");return;}
        using(var dialog=new Form{Text="Relay — Fuse",ClientSize=new Size(700,410),MinimumSize=new Size(660,450),StartPosition=FormStartPosition.CenterParent,Font=Font}){
            var list=new ListBox{Left=16,Top=16,Width=665,Height=160,HorizontalScrollbar=true};
            Func<Task> reload=async()=>{var rows=await Call("relays");list.Items.Clear();foreach(var row in rows)list.Items.Add(Data.Text(row,"address"));};await reload();
            var address=new TextBox{Left=16,Top=190,Width=665};var bootstrap=new CheckBox{Text="При добавлении/удалении менять также bootstrap",Checked=true,Left=16,Top=225,Width=665};
            var add=ActionButton("Добавить",async()=>{await Call(bootstrap.Checked?new[]{"relay-add",address.Text.Trim(),"--bootstrap"}:new[]{"relay-add",address.Text.Trim()});address.Clear();await reload();Notify("Настройка сохранена; требуется перезапуск сети");});add.SetBounds(16,263,120,32);
            var remove=ActionButton("Удалить выбранный",async()=>{if(list.SelectedItem==null)return;string value=(string)list.SelectedItem;if(MessageBox.Show(dialog,"Удалить этот адрес из настроек?", "Relay",MessageBoxButtons.OKCancel)!=DialogResult.OK)return;await Call(bootstrap.Checked?new[]{"relay-remove",value,"--bootstrap"}:new[]{"relay-remove",value});await reload();Notify("Настройка сохранена; требуется перезапуск сети");});remove.SetBounds(150,263,195,32);
            var restart=ActionButton("Перезапустить сеть",RestartNetwork);restart.SetBounds(360,263,205,32);
            var help=ActionButton("Своя relay-нода…",()=>{MessageBox.Show(dialog,"Установка своей ноды описана в docs/relay-servers.md репозитория Fuse, раздел Windows. Подготовьте Linux-сервер, установите на нём bootstrap-node по SSH и добавьте полученный публичный адрес здесь. Пароли вводятся только в терминале; приложение их не запрашивает.","Своя нода");return Task.FromResult(0);});help.SetBounds(16,310,190,32);
            var hint=new Label{Text="Изменения применяются после явного перезапуска сети. Рабочие передачи могут прерваться и возобновиться.",Left=16,Top=355,Width=660,Height=42};dialog.Controls.AddRange(new Control[]{list,address,bootstrap,add,remove,restart,help,hint});
            EventHandler feedback=(s,e)=>{hint.Text=notice.Text;hint.ForeColor=notice.ForeColor;};notice.TextChanged+=feedback;try{dialog.ShowDialog(this);}finally{notice.TextChanged-=feedback;}
        }
    }
    async Task RestartNetwork(){
        if(owner!=this){await owner.RestartNetwork();return;}
        if(ownedNode==null||ownedNode.HasExited){Failure("Ядро запущено отдельно. Перезапустите его вручную: Fuse не завершает чужой процесс.");return;}
        if(MessageBox.Show(this,"Перезапустить сеть с сохранёнными relay? Активные соединения прервутся, очередь останется сохранённой.","Перезапуск сети",MessageBoxButtons.OKCancel)!=DialogResult.OK)return;
        if(queueBusy||polling||scanning){Failure("Дождитесь завершения текущей операции и повторите перезапуск.");return;}
        restarting=true;timer.Stop();try{ownedNode.Kill();await Task.Run(()=>ownedNode.WaitForExit());ownedNode.Dispose();ownedNode=null;initialized=false;await StartNode();}finally{restarting=false;timer.Start();}await Poll();
    }
}
