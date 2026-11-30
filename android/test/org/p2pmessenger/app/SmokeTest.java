package org.p2pmessenger.app;

import android.app.*;
import android.content.*;
import android.os.Bundle;
import org.json.*;
import java.io.*;
import java.security.MessageDigest;
import java.util.*;

// Included only in the isolated Android test packages.
public class SmokeTest extends Instrumentation {
    private Bundle args;
    @Override public void onCreate(Bundle arguments){args=arguments;start();}
    void report(String key,String value){Bundle b=new Bundle();b.putString(key,value);sendStatus(0,b);}
    static String hash(File path) throws Exception {MessageDigest d=MessageDigest.getInstance("SHA-256");try(InputStream in=new FileInputStream(path)){byte[] b=new byte[131072];int n;while((n=in.read(b))!=-1)d.update(b,0,n);}StringBuilder s=new StringBuilder();for(byte b:d.digest())s.append(String.format(Locale.ROOT,"%02x",b&255));return s.toString();}
    static String hashDocument(Context c,String uri)throws Exception{MessageDigest d=MessageDigest.getInstance("SHA-256");try(InputStream in=c.getContentResolver().openInputStream(android.net.Uri.parse(uri))){if(in==null)throw new IOException("Missing exported document");byte[] b=new byte[131072];int n;while((n=in.read(b))!=-1)d.update(b,0,n);}StringBuilder s=new StringBuilder();for(byte b:d.digest())s.append(String.format(Locale.ROOT,"%02x",b&255));return s.toString();}
    void migration(Context context,Engine engine)throws Exception{
        File cfg=new File(engine.profile,"config.json"),key=new File(engine.profile,"identity.key");String keyHash=hash(key);
        JSONObject original=new JSONObject(new String(java.nio.file.Files.readAllBytes(cfg.toPath()),java.nio.charset.StandardCharsets.UTF_8));
        String old=args.getString("relay","");
        if(old.isEmpty())throw new IOException("Pass a test relay address");
        original.put("allow_private_addresses",!"relay".equals(args.getString("mode")));
        original.put("relay_nodes",new JSONArray().put(old));original.put("bootstrap_nodes",new JSONArray().put(old));String timeout=original.getString("send_timeout");
        try(FileOutputStream out=new FileOutputStream(cfg)){out.write(original.toString().getBytes(java.nio.charset.StandardCharsets.UTF_8));out.getFD().sync();}
        context.getSharedPreferences("network_defaults",0).edit().clear().commit();
        engine.configure();engine.configure();
        JSONObject result=new JSONObject(new String(java.nio.file.Files.readAllBytes(cfg.toPath()),java.nio.charset.StandardCharsets.UTF_8));
        for(String field:new String[]{"relay_nodes","bootstrap_nodes"}){JSONArray a=result.getJSONArray(field);Set<String> seen=new HashSet<>();for(int i=0;i<a.length();i++)seen.add(a.getString(i));if(a.length()!=seen.size()||!seen.contains(old))throw new IOException("Server migration failed");}
        if(!hash(key).equals(keyHash)||!timeout.equals(result.getString("send_timeout")))throw new IOException("Profile changed unexpectedly");
        report("migration","PASS: saved relay retained; identity unchanged; repeat safe");
    }
    void queueControls(Context c,Engine engine)throws Exception{
        ImportQueue q=new ImportQueue(c,engine);
        String batch=UUID.randomUUID().toString();
        q.enqueue("test",Collections.singletonList("content://"+c.getPackageName()+".test/source"),batch);
        JSONArray rows=q.snapshot();JSONObject last=rows.getJSONObject(rows.length()-1);String id=last.getString("id");
        q.action(id,"pause");q.action(id,"resume");q.action(id,"cancel");q=new ImportQueue(c,engine);q.action(id,"resume");
        rows=q.snapshot();if(!rows.getJSONObject(rows.length()-1).getString("state").equals("cancelled"))throw new IOException("Pending cancellation lost");
        q.action(id,"forget-local");report("queue","PASS: paused, resumed, cancelled before submission; cancellation survives reload");
    }
    void cardChecks(MainActivity activity)throws Exception{
        String value="Первая строка\nhttps://example.org/path";
        JSONObject event=new JSONObject().put("message_id","sample").put("direction","out").put("local_time","2026-01-02T10:00:00Z")
            .put("message",new JSONObject().put("text",value)).put("status","delivered");
        JSONObject file=new JSONObject().put("file_id","sample-file").put("name","sample.bin").put("direction","in")
            .put("time","2026-01-01T00:00:00Z").put("completed_at","2026-01-03T10:00:00Z").put("size",8).put("status","stored");
        if(ConversationAdapter.ORDER.compare(file,event)<=0||ConversationAdapter.transferred(file)!=8)throw new IOException("File ordering or byte count");
        String relay=args.getString("relay");
        if(!RelayScreen.parse("Fuse relay v1\n"+relay+"\n"+relay+"\nДля чата").equals(Collections.singletonList(relay)))throw new IOException("Relay share format");
        final java.util.concurrent.atomic.AtomicReference<Throwable> failure=new java.util.concurrent.atomic.AtomicReference<>();
        runOnMainSync(()->{try{
            ConversationAdapter adapter=new ConversationAdapter(activity);adapter.replace(Arrays.asList(event,file));
            android.view.View message=adapter.getView(0,null,null);
            android.widget.TextView body=findText(message,value);
            if(body==null||body.getUrls().length!=1||!body.getUrls()[0].getURL().equals("https://example.org/path"))throw new IOException("HTTP link");
            android.widget.TextView button=findText(message,"Скопировать");
            if(button==null)throw new IOException("Missing copy control");
            if(android.os.Build.HARDWARE.equals("ranchu")){
            button.performClick();
            ClipboardManager clip=(ClipboardManager)activity.getSystemService(Context.CLIPBOARD_SERVICE);
            if(!value.contentEquals(clip.getPrimaryClip().getItemAt(0).getText()))throw new IOException("Clipboard contents");
            }
            if(findText(adapter.getView(1,null,null),"sample.bin")==null)throw new IOException("File card");
        }catch(Throwable e){failure.set(e);}});
        if(failure.get()!=null)throw new IOException("Card controls",failure.get());
        report("cards","PASS: message link, copy control, inline file, completion order, relay parsing");
    }
    void acceptChatInvitation(MainActivity activity, Engine engine, String invited) throws Exception {
        long deadline=System.currentTimeMillis()+60000;
        android.view.View root=activity.getWindow().getDecorView();
        boolean[] opened={false}, clicked={false}, added={false};
        while(System.currentTimeMillis()<deadline && !added[0]){
            runOnMainSync(()->{
                if(!opened[0]){
                    android.view.View add=findText(root,"＋ Новый контакт");
                    if(add==null)return;
                    android.view.ViewGroup contacts=(android.view.ViewGroup)add.getParent();
                    for(int i=0;i<contacts.getChildCount();i++){
                        if(!(contacts.getChildAt(i) instanceof android.widget.ListView))continue;
                        android.widget.ListView list=(android.widget.ListView)contacts.getChildAt(i);
                        for(int pos=0;pos<list.getCount();pos++){
                            JSONObject contact=(JSONObject)list.getItemAtPosition(pos);
                            if(args.getString("peer").equals(contact.optString("peer_id"))){
                                opened[0]=list.performItemClick(list.getAdapter().getView(pos,null,list),pos,list.getItemIdAtPosition(pos));
                                return;
                            }
                        }
                    }
                }else if(!clicked[0]){
                    android.view.View button=findText(root,"Добавить relay");
                    if(button!=null && button.isEnabled())clicked[0]=button.performClick();
                }else{
                    android.view.View badge=findText(root,"Добавлено");
                    added[0]=badge!=null && !badge.isEnabled();
                }
            });
            Thread.sleep(200);
        }
        if(!added[0])throw new IOException("Chat invitation: opened="+opened[0]+" clicked="+clicked[0]);
        JSONObject cfg=engine.first("status").getJSONObject("config");
        for(String key:new String[]{"bootstrap_nodes","relay_nodes"}){
            int found=0;JSONArray nodes=cfg.getJSONArray(key);
            for(int i=0;i<nodes.length();i++)if(invited.equals(nodes.getString(i)))found++;
            if(found!=1)throw new IOException("Invited server missing or duplicated: "+key);
        }
        String health=engine.first("relay-check",invited).getString("state");
        if(!Arrays.asList("available","reserved").contains(health))throw new IOException("Invited relay: "+health);
        report("relay_chat","PASS: one tap in the received card; second server active and reachable");
    }
    private static android.widget.TextView findText(android.view.View view,String text){
        if(view instanceof android.widget.TextView && text.contentEquals(((android.widget.TextView)view).getText()))return (android.widget.TextView)view;
        if(view instanceof android.view.ViewGroup){android.view.ViewGroup group=(android.view.ViewGroup)view;
            for(int i=0;i<group.getChildCount();i++){android.widget.TextView found=findText(group.getChildAt(i),text);if(found!=null)return found;}}
        return null;
    }
    private void checkLauncherIcon(Context context) throws Exception {
        android.content.pm.PackageManager pm=context.getPackageManager();
        Intent launch=pm.getLaunchIntentForPackage(context.getPackageName());
        android.graphics.drawable.Drawable icon=pm.getActivityIcon(launch);
        if(!(icon instanceof android.graphics.drawable.AdaptiveIconDrawable))throw new IOException("Launcher did not resolve an adaptive icon");
        android.graphics.drawable.AdaptiveIconDrawable adaptive=(android.graphics.drawable.AdaptiveIconDrawable)icon;
        if(android.os.Build.VERSION.SDK_INT>=33 && adaptive.getMonochrome()==null)throw new IOException("Missing themed icon layer");
        android.graphics.Bitmap bitmap=android.graphics.Bitmap.createBitmap(256,256,android.graphics.Bitmap.Config.ARGB_8888);
        adaptive.setBounds(0,0,bitmap.getWidth(),bitmap.getHeight());
        adaptive.draw(new android.graphics.Canvas(bitmap));
        if(bitmap.getPixel(128,128)!=0xffff9848)throw new IOException("Missing orange signal at icon centre");
        try(FileOutputStream file=new FileOutputStream(new File(context.getCacheDir(),"launcher-icon.png"))){
            bitmap.compress(android.graphics.Bitmap.CompressFormat.PNG,100,file);
        }
    }
    @Override public void onStart(){
        Bundle result=new Bundle();
        try {
            Context context=getTargetContext();
            if("icon".equals(args.getString("mode"))){
                checkLauncherIcon(context);
                result.putString("result","PASS");
                finish(Activity.RESULT_OK,result);
                return;
            }
            Engine engine=new Engine(context);
            if(!engine.exists())engine.call("init");String id=engine.first("id").getString("peer_id");report("peer_id",id);
            migration(context,engine);queueControls(context,engine);
            File binary=new File(context.getApplicationInfo().nativeLibraryDir,"librelaysetup.so");
            Process helper=new ProcessBuilder(binary.getPath()).start();
            try(Writer w=new OutputStreamWriter(helper.getOutputStream(),"UTF-8")){w.write("{}\n");}
            try(BufferedReader in=new BufferedReader(new InputStreamReader(helper.getInputStream(),"UTF-8"))){
                if(!"error".equals(new JSONObject(in.readLine()).getString("type")))throw new IOException("SSH helper");
            }finally{helper.destroy();}
            report("ssh","native helper starts and rejects empty request");
            Intent launch=new Intent(context,MainActivity.class).addFlags(Intent.FLAG_ACTIVITY_NEW_TASK|Intent.FLAG_ACTIVITY_CLEAR_TASK);
            MainActivity activity=(MainActivity)startActivitySync(launch);waitForIdleSync();
            long until=System.currentTimeMillis()+90000;boolean online=false;
            while(System.currentTimeMillis()<until){try{if("online".equals(engine.first("status").optString("state"))){online=true;break;}}catch(Exception ignored){}Thread.sleep(1000);}
            if(!online)throw new IOException("Android node did not come online: "+NodeService.notice);
            boolean brandedNotification=false;
            for(android.service.notification.StatusBarNotification entry:context.getSystemService(NotificationManager.class).getActiveNotifications()){
                if(entry.getId()==1 && entry.getNotification().icon==R.drawable.fuse_signal)brandedNotification=true;
            }
            if(!brandedNotification)throw new IOException("Missing Fuse network notification icon");
            report("network","online");cardChecks(activity);
            String relayState=engine.first("relay-check",args.getString("relay")).optString("state");
            if(!Arrays.asList("reserved","available").contains(relayState))throw new IOException("relay health: "+relayState);
            report("relay",relayState);
            String peer=args==null?null:args.getString("peer");
            if(peer!=null&&!peer.isEmpty()){
                engine.call("add-contact",peer,"Windows test");
                // Controller adds this Android ID to the Windows contact list.
                if(!"relay".equals(args.getString("mode"))){
                JSONArray addresses=engine.first("status").optJSONArray("lan_addresses");
                if(addresses!=null)for(int i=0;i<addresses.length();i++){
                    String[] p=addresses.getString(i).split("/");
                    if(p.length==5&&"ip4".equals(p[1])){report("local_endpoint",p[2]+":"+p[4]);break;}
                }
                long discovery=System.currentTimeMillis()+16000;
                boolean discovered=false;
                while(System.currentTimeMillis()<discovery){
                    JSONObject routes=engine.first("status").optJSONObject("routes");
                    JSONObject route=routes==null?null:routes.optJSONObject(peer);
                    if(route!=null&&"connected".equals(route.optString("stage"))&&"lan".equals(route.optString("route"))){discovered=true;break;}
                    Thread.sleep(500);
                }
                report("discovery",discovered?"connected/lan":"explicit LAN hint required");
                long deadline=System.currentTimeMillis()+30000;
                while(!discovered){try{engine.call("connect-lan",peer,args.getString("endpoint"));break;}
                    catch(Exception e){if(System.currentTimeMillis()>deadline)throw e;Thread.sleep(800);}}
                }else{
                    long deadline=System.currentTimeMillis()+60000;
                    while(engine.first("status").optInt("reservations")==0){
                        if(System.currentTimeMillis()>deadline)throw new IOException("Missing relay reservation");
                        Thread.sleep(500);
                    }
                }
                String invited=args.getString("invited","");
                if(!invited.isEmpty() && engine.first("status").getJSONObject("config").getJSONArray("relay_nodes").toString().contains(invited))
                    throw new IOException("Invited server was active before the tap");
                report("pair","ready");
                if(!invited.isEmpty())acceptChatInvitation(activity,engine,invited);
                JSONObject sent=engine.callInput("Привет с Android 👋\nВторая строка","send",peer,"--stdin").get(0);
                if(!"delivered".equals(sent.optString("status")))throw new IOException("Text: "+sent);
                report("text",sent.toString());
                File source=new File(context.getFilesDir(),"from-android.bin");
                try(FileOutputStream out=new FileOutputStream(source)){byte[] block=new byte[1024*1024];for(int i=0;i<block.length;i++)block[i]=(byte)(i%251);for(int i=0;i<20;i++)out.write(block);out.getFD().sync();}
                context.startForegroundService(new Intent(context,NodeService.class).setAction("import").putExtra("uri","content://"+context.getPackageName()+".test/source").putExtra("peer",peer));
                String fileID="";until=System.currentTimeMillis()+30000;
                while(fileID.isEmpty()&&System.currentTimeMillis()<until){for(JSONObject row:engine.call("files",peer)){if("out".equals(row.optString("direction"))&&"from-android.bin".equals(row.optString("name")))fileID=row.getString("file_id");}Thread.sleep(100);}
                if(fileID.isEmpty())throw new IOException("SAF-style import failed: "+NodeService.notice);
                engine.call("pause-file",fileID);
                boolean paused=false;until=System.currentTimeMillis()+15000;
                while(!paused&&System.currentTimeMillis()<until){for(JSONObject row:engine.call("files",peer)){if(fileID.equals(row.optString("file_id"))&&"paused".equals(row.optString("status")))paused=true;}Thread.sleep(100);}
                if(!paused)throw new IOException("Pause did not persist");
                engine.call("resume-file",fileID);report("resume","paused task resumed");
                until=System.currentTimeMillis()+240000;boolean delivered=false,received=false;
                while(System.currentTimeMillis()<until){
                    for(JSONObject row:engine.call("files",peer)){
                        if(fileID.equals(row.optString("file_id"))&&"delivered".equals(row.optString("status"))){delivered=true;report("sent_file",row.optString("route")+":"+row.optLong("progress"));}
                        if("in".equals(row.optString("direction"))&&"stored".equals(row.optString("status"))&&"from-windows.bin".equals(row.optString("name"))&&row.optString("export_path").startsWith("content://")){if(!hashDocument(context,row.getString("export_path")).equals(row.optString("sha256")))throw new IOException("Downloaded SHA mismatch");received=true;}
                    }
                    if(delivered&&received)break;Thread.sleep(2000);
                }
                if(!delivered||!received)throw new IOException("File timeout: sent="+delivered+" received="+received);
                for(JSONObject r:engine.call("files",peer)){
                    if("in".equals(r.optString("direction"))&&"from-windows.bin".equals(r.optString("name")))
                        NodeService.current.downloads.deleteExport(r);
                }
                report("files","20 MiB each direction, inbound SHA verified");
            }
            result.putString("result","PASS");result.putString("peer_id",id);finish(Activity.RESULT_OK,result);
        }catch(Throwable e){result.putString("result","FAIL");result.putString("error",e.toString()+(e.getCause()==null?"":" · "+e.getCause()));finish(Activity.RESULT_CANCELED,result);}
    }
}
