package org.p2pmessenger.app;

import android.app.*;
import android.content.*;
import android.graphics.Typeface;
import android.view.*;
import android.widget.*;
import org.json.*;
import java.util.*;

final class RelayScreen {
    private static final String HEADER="Fuse relay v1", FOOTER="Это публичные адреса подключения, без SSH-паролей и приватных ключей.";
    final MainActivity a;
    private final Engine engine;
    private final SharedPreferences labels;
    private final Map<String,String> health=new HashMap<>();
    private Set<String> active = new HashSet<>();
    private final Set<List<String>> pending = new HashSet<>();
    final RelayInstaller installer;
    RelayScreen(MainActivity a,Engine engine){
        this.a=a;this.engine=engine;labels=a.getSharedPreferences("relay_labels",0);installer=new RelayInstaller(a,this);
    }
    static List<String> parse(String message){
        String[] lines=message.replace("\r","").split("\n");
        LinkedHashSet<String> addresses=new LinkedHashSet<>();
        if(lines.length>0 && HEADER.equals(lines[0].trim())) for(int i=1;i<lines.length;i++){
            String s=lines[i].trim();
            if(!s.startsWith("/"))break;
            if(!s.contains("/p2p/")||s.matches("(?s).*\\s.*"))return Collections.emptyList();
            addresses.add(s);
        }
        return new ArrayList<>(addresses);
    }
    static String endpoint(String addr){
        String[] p=addr.split("/");
        if(p.length<3)return "Сервер relay";
        String host=p[2];
        for(int i=3;i+1<p.length;i++)if(p[i].equals("tcp")||p[i].equals("udp"))
            return (host.contains(":")?"["+host+"]":host)+":"+p[i+1];
        return host;
    }
    String summary(List<String> addresses){
        StringBuilder title=new StringBuilder(addresses.size()==1?"Сервер для связи":"Серверы для связи · "+addresses.size());
        for(int i=0;i<Math.min(3,addresses.size());i++)title.append('\n').append(label(addresses.get(i)));
        if(addresses.size()>3)title.append("\nЕщё серверов: ").append(addresses.size()-3);
        return title.toString();
    }
    private String label(String addr){return labels.getString(addr,endpoint(addr));}
    private static String state(String key){
        switch(key){case "reserved":return "Подключён · канал зарезервирован";case "available":return "Доступен";case "unreachable":return "Не отвечает";case "unsupported":return "Сервер не поддерживает relay";case "checking":return "Проверяем…";default:return "Ещё не проверен";}
    }
    private LinearLayout column(){
        LinearLayout box=a.column();box.setPadding(a.dp(20),a.dp(8),a.dp(20),a.dp(12));return box;
    }
    private ScrollView scroll(LinearLayout box){ScrollView v=new ScrollView(a);v.addView(box);return v;}
    private List<String> addresses()throws Exception{
        List<String> out=new ArrayList<>();for(JSONObject r:engine.call("relays"))out.add(r.getString("address"));return out;
    }
    void show(){
        if(!engine.exists()){a.error("Сначала создайте свой ID");return;}
        a.background(()->{List<String> saved=addresses();a.runOnUiThread(()->settings(saved));});
    }
    private void settings(List<String> saved){
        if(a.isDestroyed()||a.isFinishing())return;
        LinearLayout box=column();
        AlertDialog dialog=new AlertDialog.Builder(a).setTitle("Relay-серверы").setView(scroll(box)).setNegativeButton("Закрыть",null).create();
        if(saved.isEmpty())box.addView(a.text("Relay помогает соединиться, когда прямой канал недоступен.",15,MainActivity.MUTED));
        for(String address:saved){
            LinearLayout item=a.column();item.setPadding(0,a.dp(10),0,a.dp(10));
            TextView name=a.text(label(address),17,MainActivity.INK);name.setTypeface(null,Typeface.BOLD);item.addView(name);
            if(!label(address).equals(endpoint(address)))item.addView(a.text(endpoint(address),13,MainActivity.MUTED));
            TextView status=a.text("",14,MainActivity.MUTED);item.addView(status);box.addView(item);
            String previous=health.getOrDefault(address,"unknown");status.setText(NodeService.running?state(previous):"Сеть остановлена");
            if(NodeService.running)probe(address,status,dialog);
            item.setOnClickListener(v->{dialog.dismiss();details(address,true);});
        }
        box.addView(a.button("Добавить готовый relay",false,()->{dialog.dismiss();addForm();}));
        box.addView(a.button("Установить на свой сервер",true,()->{dialog.dismiss();installer.show();}));
        if(!saved.isEmpty())box.addView(a.button("Перезапустить сеть",false,()->{dialog.dismiss();restart();}));
        dialog.show();
    }
    private void probe(String address,TextView status,AlertDialog dialog){
        status.setText(state("checking"));
        a.background(()->{
            String result;
            try{result=engine.first("relay-check",address).optString("state","unknown");}catch(Exception e){result="unknown";}
            String value=result;a.runOnUiThread(()->{
                if(!dialog.isShowing())return;
                health.put(address,value);status.setText(state(value));
                status.setTextColor(value.equals("available")||value.equals("reserved")?MainActivity.GREEN:MainActivity.MUTED);
            });
        });
    }
    private void restart(){
        new AlertDialog.Builder(a).setTitle("Перезапустить сеть?").setMessage("Текущие соединения ненадолго прервутся. Fuse применит сохранённый список серверов.")
            .setNegativeButton("Позже",null).setPositiveButton("Перезапустить",(d,w)->a.startForegroundService(new Intent(a,NodeService.class).setAction("restart"))).show();
    }
    private void details(String address,boolean saved){
        LinearLayout box=column();TextView raw=a.text(address,13,MainActivity.INK);raw.setTextIsSelectable(true);box.addView(raw);
        EditText name=new EditText(a);name.setSingleLine();name.setHint("Название на этом устройстве");name.setText(labels.getString(address,""));if(saved)box.addView(name);
        box.addView(a.button("Скопировать адрес",false,()->a.copy("Relay",address)));
        AlertDialog.Builder d=new AlertDialog.Builder(a).setTitle(endpoint(address)).setView(scroll(box)).setNegativeButton("Закрыть",null);
        if(saved)d.setPositiveButton("Сохранить",(x,w)->{labels.edit().putString(address,name.getText().toString().trim().isEmpty()?endpoint(address):name.getText().toString().trim()).apply();show();})
            .setNeutralButton("Удалить",(x,w)->new AlertDialog.Builder(a).setTitle("Удалить "+label(address)+"?").setNegativeButton("Отмена",null)
                .setPositiveButton("Удалить",(y,z)->a.background(()->{engine.call("relay-remove",address,"--bootstrap");labels.edit().remove(address).apply();a.runOnUiThread(this::show);})).show());
        d.show();
    }
    private void addForm(){
        LinearLayout box=column();EditText address=new EditText(a);address.setHint("Публичный адрес /…/p2p/…");box.addView(address);
        CheckBox bootstrap=new CheckBox(a);bootstrap.setText("Использовать и для поиска устройств");bootstrap.setChecked(true);box.addView(bootstrap);
        new AlertDialog.Builder(a).setTitle("Добавить готовый relay").setView(box).setNegativeButton("Отмена",null)
            .setPositiveButton("Добавить",(d,w)->add(Collections.singletonList(address.getText().toString().trim()),bootstrap.isChecked())).show();
    }
    void installed(String address){
        a.background(()->{
            try{engine.call("relay-add",address,"--bootstrap");}
            catch(Exception e){a.runOnUiThread(()->new AlertDialog.Builder(a).setTitle("Relay установлен, адрес ещё не сохранён")
                .setMessage(endpoint(address)+"\n"+e.getMessage()).setNegativeButton("Скопировать адрес",(d,w)->a.copy("Relay",address))
                .setPositiveButton("Повторить",(d,w)->installed(address)).show());return;}
            a.runOnUiThread(()->{a.toast("Relay установлен и добавлен");restart();});
        });
    }
    void add(List<String> addresses,boolean bootstrap){
        a.background(()->{int count=0;try{
            for(String address:addresses){if(bootstrap)engine.call("relay-add",address,"--bootstrap");else engine.call("relay-add",address);count++;}
        }catch(Exception e){throw new java.io.IOException("Сохранено "+count+" из "+addresses.size()+". "+e.getMessage());}
        a.runOnUiThread(()->{a.toast("Серверы сохранены");restart();});});
    }
    void share(String peer){
        a.background(()->{List<String> list=addresses();a.runOnUiThread(()->{
            if(list.isEmpty()){a.error("Сначала добавьте сервер в разделе Relay");return;}
            if(list.size()==1)send(peer,list);else select(list,chosen->send(peer,chosen));
        });});
    }
    private void send(String peer,List<String> addresses){
        a.background(()->{
            engine.callInput(HEADER+"\n"+android.text.TextUtils.join("\n",addresses)+"\n"+FOOTER,"send",peer,"--stdin");
            a.runOnUiThread(a::poll);
        });
    }
    private static Set<String> addresses(JSONArray values){
        Set<String> addresses=new HashSet<>();
        if(values!=null)for(int i=0;i<values.length();i++)addresses.add(values.optString(i));
        return addresses;
    }
    boolean syncActive(JSONObject config){
        if(config==null)return false;
        Set<String> next=addresses(config.optJSONArray("relay_nodes"));
        next.retainAll(addresses(config.optJSONArray("bootstrap_nodes")));
        if(next.equals(active))return false;
        active=next;
        return true;
    }
    boolean configured(List<String> addresses){return active.containsAll(addresses);}
    boolean adding(List<String> addresses){return pending.contains(addresses);}
    void receive(List<String> addresses){
        if(configured(addresses)||!pending.add(addresses))return;
        a.refreshRelayCards();
        a.background(()->{
            try{
                JSONObject result=engine.callInput(new JSONArray(addresses).toString(),"relay-accept","--stdin").get(0);
                if(!result.getBoolean("active"))NodeService.start(a);
                a.runOnUiThread(()->{active.addAll(addresses);a.refreshRelayCards();a.poll();});
            }finally{
                a.runOnUiThread(()->{pending.remove(addresses);a.refreshRelayCards();});
            }
        });
    }
    interface Choice{void accept(List<String> selected);}
    private void select(List<String> addresses,Choice choice){
        String[] names=new String[addresses.size()];boolean[] checks=new boolean[addresses.size()];
        for(int i=0;i<names.length;i++){names[i]=label(addresses.get(i));checks[i]=true;}
        AlertDialog dialog=new AlertDialog.Builder(a).setTitle("Отправить relay в чат")
            .setMultiChoiceItems(names,checks,(d,i,checked)->checks[i]=checked)
            .setNegativeButton("Закрыть",null).setNeutralButton("Адреса",null).setPositiveButton("Отправить",null).create();
        dialog.show();dialog.getButton(-3).setOnClickListener(v->new AlertDialog.Builder(a).setTitle("Адрес сервера")
            .setItems(names,(d,i)->details(addresses.get(i),false)).setNegativeButton("Назад",null).show());
        dialog.getButton(-1).setOnClickListener(v->{List<String> selected=new ArrayList<>();
            for(int i=0;i<addresses.size();i++)if(checks[i])selected.add(addresses.get(i));
            if(selected.isEmpty()){a.toast("Выберите сервер");return;}dialog.dismiss();choice.accept(selected);
        });
    }
}
