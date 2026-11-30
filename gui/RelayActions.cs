using System;
using System.Collections;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;

sealed partial class Messenger {
    RelayNames localRelayNames;
    readonly HashSet<string> acceptingInvitations=new HashSet<string>();
    readonly Dictionary<string,string> relayStates=new Dictionary<string,string>();
    readonly Dictionary<string,DateTime> relayChecks=new Dictionary<string,DateTime>();
    readonly Dictionary<string,Task<string>> relayProbes=new Dictionary<string,Task<string>>();
    RelayNames Names {get{return owner.localRelayNames??(owner.localRelayNames=new RelayNames(data));}}
    async Task<string[]> SavedRelays(){if(!File.Exists(Path.Combine(data,"config.json")))return new string[0];return (await Call("relays")).Select(x=>Data.Text(x,"address")).Distinct().ToArray();}
    Task<string> ProbeRelay(string address){
        if(owner!=this)return owner.ProbeRelay(address);
        Task<string> pending;if(relayProbes.TryGetValue(address,out pending))return pending;
        return relayProbes[address]=ReadHealth(address);
    }
    async Task<string> ReadHealth(string address){
        string state="unknown";
        try {state=Data.Text((await Call("relay-check",address))[0],"state");return state;}
        finally{relayStates[address]=state;relayChecks[address]=DateTime.UtcNow;relayProbes.Remove(address);}
    }
    void UpdateChatRelays(Dictionary<string,object> status) {
        var cards=timeline.VisibleCards.OfType<MessageCard>().Where(c=>c.RelayAddresses.Length>0).ToArray();if(cards.Length==0)return;
        object raw;var config=status.TryGetValue("config",out raw)?raw as Dictionary<string,object>:null;
        var addresses=config!=null&&config.TryGetValue("relay_nodes",out raw)?raw as IEnumerable:null;
        var saved=new HashSet<string>(addresses==null?Enumerable.Empty<string>():addresses.Cast<string>());
        var bootstrap=config!=null&&config.TryGetValue("bootstrap_nodes",out raw)?raw as IEnumerable:null;
        var configured=new HashSet<string>(bootstrap==null?Enumerable.Empty<string>():bootstrap.Cast<string>());
        configured.IntersectWith(saved);
        foreach(var addr in cards.SelectMany(c=>c.RelayAddresses.Take(3)).Distinct().Where(saved.Contains)){
            DateTime last;if(owner.relayChecks.TryGetValue(addr,out last)&&DateTime.UtcNow-last<TimeSpan.FromSeconds(30))continue;
            if(owner.relayProbes.Count<4&&!owner.relayProbes.ContainsKey(addr))CheckVisibleRelay(addr);
        }
        timeline.UpdateRelayCards(addr=>{
            string state;if(!owner.relayStates.TryGetValue(addr,out state))state=saved.Contains(addr)?"checking":"unsaved";
            return Names.Describe(addr).Title+"  ·  "+RelayDialog.HealthText(state);
        },configured.Contains);
    }
    async void CheckVisibleRelay(string address){try{await ProbeRelay(address);}catch(Exception){/* ReadHealth recorded the unknown state. */}}
    async Task ImportRelays(string[] addresses){
        string invitation=String.Join("\n",addresses);
        if(addresses.Length==0||!owner.acceptingInvitations.Add(invitation))return;
        try{
            var result=(await core.Call(Data.Serializer().Serialize(addresses),"relay-accept","--stdin")).Checked().Single();
            if(!Convert.ToBoolean(result["active"]))await owner.StartNode();
            Notify(addresses.Length==1?"Relay добавлен":"Все relay добавлены");
            await Poll();
        }finally{owner.acceptingInvitations.Remove(invitation);}
    }
    async Task ManageRelays(){await OpenRelays(RelayView.Settings);}
    async Task ShareRelays(){if(NeedContact())await OpenRelays(RelayView.Share);}

    async Task OpenRelays(RelayView view){
        if(!initialized&&view!=RelayView.Settings)throw new IOException("Сначала подключите профиль.");
        string recipient=peer,contact=contacts.SelectedItem==null?"":contacts.SelectedItem.ToString();
        var known=await SavedRelays();
        if(view==RelayView.Share&&(recipient!=peer||known.Length==0)){
            if(known.Length==0)Notify("Добавьте сервер в настройках relay.");return;
        }
        if(view==RelayView.Share&&known.Length==1){await SendText(RelayShare.Format(known));return;}
        using(var dialog=new RelayDialog(view,contact,known.Select(Names.Describe),known,ProbeRelay)){
            dialog.Icon=Icon;
            dialog.Details=async relay=>{
                try{
                    if(await EditRelay(dialog,relay,view==RelayView.Settings))await ReloadRelays(dialog);
                }catch(Exception e){dialog.Feedback(e.Message);}
            };
            dialog.Add=async()=>{try{if(await EditRelay(dialog,null,true))await ReloadRelays(dialog);}catch(Exception e){dialog.Feedback(e.Message);}};
            dialog.Restart=RestartNetwork;
            dialog.Deploy=async()=>{try{if(DeployRelay(dialog))await ReloadRelays(dialog);}catch(Exception e){dialog.Feedback(e.Message);}};
            EventHandler feedback=(s,e)=>dialog.Feedback(notice.Text);if(view==RelayView.Settings)notice.TextChanged+=feedback;
            DialogResult result;
            try{result=dialog.ShowDialog(this);}finally{if(view==RelayView.Settings)notice.TextChanged-=feedback;}
            if(result!=DialogResult.OK)return;
            var selected=dialog.SelectedAddresses;
            if(view==RelayView.Share&&selected.Length>0&&peer==recipient)await SendText(RelayShare.Format(selected));

        }
    }
    async Task ReloadRelays(RelayDialog dialog){
        var saved=await SavedRelays();if(dialog.IsDisposed)return;
        dialog.SetServers(saved.Select(Names.Describe));await dialog.CheckHealth();
    }

    async Task<bool> EditRelay(RelayDialog parent,RelayEndpoint relay,bool editable){
        bool adding=relay==null;
        using(var editor=new Form()){
            string title=adding?"Добавить сервер":relay.Title;
            RelayDialog.Setup(editor,title,520,editable?335:226);editor.Icon=Icon;
            var body=RelayDialog.Column();body.Padding=new Padding(18);editor.AutoScroll=true;editor.Controls.Add(body);
            var name=new TextBox{Text=adding?"":relay.Name,MaxLength=64,Dock=DockStyle.Top,Margin=new Padding(0,3,0,10),AccessibleName="Название на этом устройстве"};
            if(editable){RelayDialog.Append(body,RelayDialog.LabelFor("Название на этом устройстве (необязательно)",Theme.Heading,Theme.Ink));RelayDialog.Append(body,name);}
            RelayDialog.Append(body,RelayDialog.LabelFor("Полный адрес подключения",Theme.Heading,Theme.Ink));
            var address=new TextBox{Text=adding?"":relay.Address,Multiline=true,WordWrap=true,ReadOnly=!adding,Dock=DockStyle.Top,
                Height=Theme.Body.Height*3+8,ScrollBars=ScrollBars.Vertical,MaxLength=2048,Margin=new Padding(0,4,0,8),AccessibleName="Полный адрес подключения"};
            RelayDialog.Append(body,address);
            var bootstrap=new CheckBox{Text=adding?"Также использовать для поиска контактов":"При удалении убрать и из серверов поиска",Checked=true,AutoSize=true};
            if(editable)RelayDialog.Append(body,bootstrap);
            var actions=RelayDialog.Bar();actions.Margin=new Padding(0,8,0,0);RelayDialog.Append(body,actions);
            if(!adding)actions.Controls.Add(RelayDialog.ButtonFor("Копировать адрес",()=>{
                try{Clipboard.SetText(relay.Address);}catch(System.Runtime.InteropServices.ExternalException){MessageBox.Show(editor,"Буфер обмена занят. Повторите копирование.");}
            }));
            if(editable&&!adding)actions.Controls.Add(RelayDialog.ButtonFor("Удалить…",()=>{
                if(MessageBox.Show(editor,"Убрать «"+relay.Title+"» из сохранённых серверов?","Удаление сервера",MessageBoxButtons.OKCancel)!=DialogResult.OK)return;
                editor.DialogResult=DialogResult.Abort;
            }));
            var footer=RelayDialog.Bar();footer.FlowDirection=FlowDirection.RightToLeft;footer.Margin=new Padding(0,10,0,0);RelayDialog.Append(body,footer);
            var done=RelayDialog.ButtonFor(adding?"Добавить":editable?"Сохранить":"Готово",()=>editor.DialogResult=DialogResult.OK,true);
            if(adding){done.Enabled=false;address.TextChanged+=(s,e)=>done.Enabled=!String.IsNullOrWhiteSpace(address.Text);}
            footer.Controls.Add(done);editor.AcceptButton=done;
            var cancel=RelayDialog.ButtonFor("Отмена",()=>editor.DialogResult=DialogResult.Cancel);if(editable)footer.Controls.Add(cancel);editor.CancelButton=editable?cancel:done;
            var result=editor.ShowDialog(parent);
            if(!editable||result==DialogResult.Cancel)return false;
            if(result==DialogResult.Abort){
                await Call(bootstrap.Checked?new[]{"relay-remove",relay.Address,"--bootstrap"}:new[]{"relay-remove",relay.Address});
            }else if(result==DialogResult.OK){
                if(adding){string raw=address.Text.Trim();if(!File.Exists(Path.Combine(data,"config.json")))await Call("init");await Call(bootstrap.Checked?new[]{"relay-add",raw,"--bootstrap"}:new[]{"relay-add",raw});relay=Names.Describe(raw);}
                Names.Save(relay,name.Text);
            }else return false;
            parent.Feedback(adding||result==DialogResult.Abort?"Список сохранён. Перезапустите сеть, чтобы применить изменения.":"Название сохранено.");
            return true;
        }
    }
}
