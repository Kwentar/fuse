package org.p2pmessenger.app;

import android.content.*;
import android.database.Cursor;
import android.net.Uri;
import android.provider.OpenableColumns;
import org.json.*;
import java.io.*;
import java.nio.charset.StandardCharsets;
import java.util.*;

final class ImportQueue {
    private final Context context;private final Engine engine;private final SharedPreferences prefs;
    private final Object lock=new Object();private volatile boolean stopped;
    private volatile boolean interruptCopy;
    private volatile String active="";private volatile long copied,size;
    ImportQueue(Context c,Engine e){context=c;engine=e;prefs=c.getSharedPreferences("import_queue",0);}
    private JSONArray read(){try{return new JSONArray(prefs.getString("queue","[]"));}catch(Exception e){throw new IllegalStateException("Очередь повреждена",e);}}
    private void save(JSONArray rows)throws IOException{if(!prefs.edit().putString("queue",rows.toString()).commit())throw new IOException("Не удалось сохранить очередь");}
    void enqueue(String peer,List<String> uris,String batch)throws Exception{synchronized(lock){JSONArray rows=read();
        SharedPreferences.Editor batches=prefs.edit().putString("latest",batch).putString("latest:"+peer,batch);
        for(String raw:new LinkedHashSet<>(uris)){JSONObject r=new JSONObject();r.put("id",UUID.randomUUID().toString());if(!"content".equals(Uri.parse(raw).getScheme()))throw new IOException("Требуется content URI");
        r.put("time",java.time.Instant.now().toString()).put("batch",batch);
        batches.putString("batch:"+r.getString("id"),batch).putString("source:"+r.getString("id"),raw);r.put("uri",raw);r.put("peer",peer);r.put("name","Ожидает подготовки");
        try(Cursor info=context.getContentResolver().query(Uri.parse(raw),new String[]{OpenableColumns.DISPLAY_NAME,OpenableColumns.SIZE},null,null,null)){
            if(info!=null&&info.moveToFirst()){
                int n=info.getColumnIndex(OpenableColumns.DISPLAY_NAME),k=info.getColumnIndex(OpenableColumns.SIZE);
                if(n>=0&&!info.isNull(n))r.put("name",MediaFiles.safeName(info.getString(n)));
                if(k>=0&&!info.isNull(k))r.put("size",Math.max(0,info.getLong(k)));
            }
        }catch(RuntimeException ignored){}r.put("state","queued");rows.put(r);}if(!batches.putString("queue",rows.toString()).commit())throw new IOException("Не удалось сохранить группу файлов");lock.notifyAll();}}
    JSONArray snapshot(){synchronized(lock){JSONArray rows=read();for(int i=0;i<rows.length();i++){JSONObject r=rows.optJSONObject(i);if(r!=null&&active.equals(r.optString("id"))){try{r.put("copied",copied);r.put("size",size);}catch(JSONException ignored){}}}return rows;}}
    private JSONObject find(String id)throws JSONException {
        JSONArray rows=read();
        for(int i=0;i<rows.length();i++)if(id.equals(rows.getJSONObject(i).getString("id")))return rows.getJSONObject(i);
        return null;
    }
    private boolean allowed(JSONObject item)throws JSONException {
        JSONObject current=find(item.getString("id"));
        return current!=null && !Arrays.asList("paused","cancelled").contains(current.optString("state"));
    }
    private void cleanup(JSONObject item)throws Exception {
        String id=UUID.fromString(item.getString("id")).toString();
        File dir=new File(context.getFilesDir(),"outbox/"+id);
        File[] files=dir.listFiles();
        if(files!=null)for(File f:files)if(f.isFile()&&!f.delete())throw new IOException("Не удалось удалить внутреннюю копию");
        if(dir.exists()&&!dir.delete())throw new IOException("Не удалось очистить папку подготовки");
    }
    boolean action(String id,String action)throws Exception {
        synchronized(lock){
            JSONObject q=find(id);
            if(q==null)return false;
            if(q.optBoolean("submitting")){
                for(JSONObject r:engine.call("files",q.getString("peer")))if(id.equals(r.optString("file_id"))){
                    update(q,true);return false;
                }
            }
            if(id.equals(active)&&!"resume".equals(action))interruptCopy=true;
            if("forget".equals(action)||"forget-local".equals(action)){
                update(q,true);
                if("forget-local".equals(action))cleanup(q);
            }else{
                String previous=q.optString("state");
                if("cancelled".equals(previous))return true;
                q.put("state","pause".equals(action)?"paused":"cancel".equals(action)?"cancelled":"queued");
                q.remove("error");update(q,false);
                if("cancel".equals(action))cleanup(q);
            }
            lock.notifyAll();return true;
        }
    }
    void retry(String id)throws Exception{action(id,"resume");}
    void stop(){stopped=true;synchronized(lock){lock.notifyAll();}}
    private void update(JSONObject value,boolean remove)throws Exception{synchronized(lock){JSONArray old=read(),next=new JSONArray();for(int i=0;i<old.length();i++){JSONObject row=old.getJSONObject(i);if(row.getString("id").equals(value.getString("id"))){if(!remove)next.put(value);}else next.put(row);}save(next);}}
    void run(){
        while(!stopped){JSONObject item=null;try{
            synchronized(lock){JSONArray rows=read();for(int i=0;i<rows.length();i++){JSONObject r=rows.getJSONObject(i);if(Arrays.asList("queued","copying").contains(r.optString("state"))){item=r;interruptCopy=false;active=r.getString("id");break;}}if(item==null){lock.wait(1000);continue;}}
            copied=0;size=0;copy(item);
        }catch(InterruptedException e){return;}catch(Exception e){if(stopped)return;if(item!=null)try{synchronized(lock){if(!allowed(item))continue;item.put("state","failed").put("error",e.getMessage());update(item,false);}}catch(Exception ignored){}NodeService.notice="Подготовка: "+e.getMessage();}finally{active="";}}
    }
    private void copy(JSONObject item)throws Exception{
        Uri uri=Uri.parse(item.getString("uri"));String name=item.optBoolean("staged")?item.getString("name"):"file.bin";
        if(item.optBoolean("staged"))size=item.optLong("size");
        else try(Cursor c=context.getContentResolver().query(uri,new String[]{OpenableColumns.DISPLAY_NAME,OpenableColumns.SIZE},null,null,null)){if(c!=null&&c.moveToFirst()){int n=c.getColumnIndex(OpenableColumns.DISPLAY_NAME),s=c.getColumnIndex(OpenableColumns.SIZE);if(n>=0&&!c.isNull(n))name=c.getString(n);if(s>=0&&!c.isNull(s))size=c.getLong(s);}}
        name=MediaFiles.safeName(name);if(name.getBytes(StandardCharsets.UTF_8).length>255)throw new IOException("Слишком длинное имя: "+name);
        synchronized(lock){if(!allowed(item))return;
        item.put("name",name).put("state","copying").put("size",size);update(item,false);
        }
        File dir=new File(context.getFilesDir(),"outbox/"+item.getString("id"));synchronized(lock){if(!allowed(item))return;if(!dir.exists()&&!dir.mkdirs())throw new IOException("Не удалось создать папку исходника");}
        File file=new File(dir,name);
        // A successfully staged copy survives an uncertain queue-file response.
        if(!item.optBoolean("staged")){
            try(InputStream in=MediaFiles.original(context,uri);FileOutputStream out=new FileOutputStream(file)){
                byte[] block=new byte[128*1024];int n;while((n=in.read(block))!=-1){if(stopped)throw new IOException("Подготовка приостановлена");if(interruptCopy)return;out.write(block,0,n);copied+=n;}out.getFD().sync();
            }
            synchronized(lock){if(!allowed(item))return;item.put("staged",true);update(item,false);}
        }
        boolean ready=false;for(int i=0;i<60&&!stopped&&!interruptCopy;i++){try{engine.call("status");ready=true;break;}catch(Exception e){Thread.sleep(500);}}
        if(interruptCopy)return;
        if(!ready)throw new IOException("Сеть не запущена — нажмите продолжить позже");
        synchronized(lock){if(stopped||!allowed(item))return;
        item.put("submitting",true);update(item,false);
        engine.call("queue-file",item.getString("peer"),file.getAbsolutePath(),item.getString("id"));
        update(item,true);}
        NodeService.notice="Добавлено в очередь: "+name;
    }
}
