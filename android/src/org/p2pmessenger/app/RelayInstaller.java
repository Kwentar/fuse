package org.p2pmessenger.app;

import android.app.*;
import android.content.*;
import android.net.Uri;
import android.text.InputType;
import android.view.*;
import android.widget.*;
import org.json.*;
import java.io.*;
import java.nio.charset.StandardCharsets;
import java.util.concurrent.*;

final class RelayInstaller {
    static final int PICK_KEY=31;
    private final MainActivity a;
    private final RelayScreen relays;
    private Uri key;
    private Button keyButton;
    private volatile Process child;
    private volatile boolean cancelled;
    private AlertDialog progress,prompt;
    RelayInstaller(MainActivity activity,RelayScreen relays){a=activity;this.relays=relays;}
    private EditText field(LinearLayout form,String hint,String value,int type){
        EditText field=new EditText(a);field.setSingleLine();field.setInputType(type);field.setHint(hint);field.setText(value);
        field.setSaveEnabled(false);if(android.os.Build.VERSION.SDK_INT>=26)field.setImportantForAutofill(View.IMPORTANT_FOR_AUTOFILL_NO);
        form.addView(field);return field;
    }
    void selected(Uri uri){if(keyButton!=null&&uri!=null&&"content".equals(uri.getScheme())){key=uri;keyButton.setText("SSH-ключ выбран · заменить");}}
    void show(){
        key=null;LinearLayout form=a.column();form.setPadding(a.dp(20),0,a.dp(20),a.dp(12));
        form.addView(a.text("Fuse установит службу на Linux x86_64 с systemd. Нужны права root или sudo.",14,MainActivity.MUTED));
        EditText host=field(form,"IP сервера","",InputType.TYPE_CLASS_TEXT|InputType.TYPE_TEXT_FLAG_NO_SUGGESTIONS);
        EditText user=field(form,"Пользователь SSH","root",InputType.TYPE_CLASS_TEXT);
        EditText pwd=field(form,"Пароль SSH (или выберите ключ)","",InputType.TYPE_CLASS_TEXT|InputType.TYPE_TEXT_VARIATION_PASSWORD);
        keyButton=a.button("Выбрать SSH-ключ",false,()->a.startActivityForResult(new Intent(Intent.ACTION_OPEN_DOCUMENT).addCategory(Intent.CATEGORY_OPENABLE).setType("*/*"),PICK_KEY));form.addView(keyButton);
        LinearLayout ports=a.column();ports.setVisibility(View.GONE);form.addView(a.button("Порты подключения",false,()->ports.setVisibility(ports.getVisibility()==View.GONE?View.VISIBLE:View.GONE)));form.addView(ports);
        ports.addView(a.text("SSH",13,MainActivity.MUTED));EditText ssh=field(ports,"SSH","22",InputType.TYPE_CLASS_NUMBER);
        ports.addView(a.text("Relay",13,MainActivity.MUTED));EditText port=field(ports,"Relay","4001",InputType.TYPE_CLASS_NUMBER);
        ScrollView scroll=new ScrollView(a);scroll.addView(form);
        AlertDialog formDialog=new AlertDialog.Builder(a).setTitle("Установить свой relay").setView(scroll).setNegativeButton("Отмена",null).setPositiveButton("Установить",null).create();
        formDialog.show();formDialog.getWindow().addFlags(WindowManager.LayoutParams.FLAG_SECURE);
        formDialog.getButton(-1).setOnClickListener(v->{try{
            if(host.getText().toString().trim().isEmpty()){host.setError("Введите IP сервера");return;}
            if(pwd.length()==0&&key==null){pwd.setError("Введите пароль или выберите ключ");return;}
            JSONObject req=new JSONObject().put("Host",host.getText().toString().trim()).put("User",user.getText().toString().trim())
                .put("Password",pwd.getText().toString()).put("SSHPort",Integer.parseInt(ssh.getText().toString())).put("RelayPort",Integer.parseInt(port.getText().toString()));
            Uri selected=key;key=null;pwd.setText("");formDialog.dismiss();start(req,selected);
        }catch(Exception e){a.error("Проверьте параметры подключения");}});
    }
    void close(){
        cancelled=true;Process p=child;if(p!=null)p.destroyForcibly();
        if(prompt!=null)prompt.dismiss();if(progress!=null)progress.dismiss();
    }
    private String ask(String kind,String text)throws Exception{
        CompletableFuture<String> reply=new CompletableFuture<>();a.runOnUiThread(()->{
            if(cancelled||a.isDestroyed()){reply.complete(null);return;}
            boolean trust="host_key".equals(kind);
            AlertDialog.Builder builder=new AlertDialog.Builder(a).setTitle(trust?"Доверять ключу сервера?":"Подтвердите SSH-вход").setMessage(text);
            EditText secret=new EditText(a);
            if(!trust){secret.setSingleLine();secret.setSaveEnabled(false);secret.setInputType(129);builder.setView(secret);}
            prompt=builder.setNegativeButton("Отмена",(d,w)->reply.complete(null))
                .setPositiveButton(trust?"Доверять":"Продолжить",(d,w)->reply.complete(trust?"trust":secret.getText().toString())).create();
            prompt.setOnDismissListener(d->reply.complete(null));prompt.show();prompt.getWindow().addFlags(WindowManager.LayoutParams.FLAG_SECURE);
        });return reply.get();
    }
    private void start(JSONObject req,Uri selected){
        cancelled=false;progress=new AlertDialog.Builder(a).setTitle("Установка relay").setMessage("Готовим компоненты…")
            .setCancelable(false).setNegativeButton("Прервать",(d,w)->close()).show();
        a.background(()->{
            File payload=File.createTempFile("relay-", ".bin",a.getCacheDir());
            try {
                try(InputStream in=a.getAssets().open("bootstrap-node-linux-amd64");OutputStream out=new FileOutputStream(payload)){
                    byte[] block=new byte[65536];int n;while((n=in.read(block))!=-1){if(cancelled)return;out.write(block,0,n);}
                }
                if(selected!=null)try(InputStream in=a.getContentResolver().openInputStream(selected);ByteArrayOutputStream out=new ByteArrayOutputStream()){
                    if(in==null)throw new IOException("Не удалось открыть ключ");
                    byte[] block=new byte[8192];int n;while((n=in.read(block))!=-1){if(out.size()+n>1048576)throw new IOException("Ключ больше 1 МБ");out.write(block,0,n);}
                    req.put("KeyPEM",android.util.Base64.encodeToString(out.toByteArray(),android.util.Base64.NO_WRAP));
                }
                ProcessBuilder pb=new ProcessBuilder(new File(a.getApplicationInfo().nativeLibraryDir,"librelaysetup.so").getPath());
                pb.environment().put("HOME",a.getFilesDir().getPath());pb.environment().put("FUSE_RELAY_PAYLOAD",payload.getPath());
                if(cancelled)return;
                Process p=pb.start();child=p;
                if(cancelled){p.destroyForcibly();return;}
                try(BufferedWriter out=new BufferedWriter(new OutputStreamWriter(p.getOutputStream(),StandardCharsets.UTF_8));
                    BufferedReader in=new BufferedReader(new InputStreamReader(p.getInputStream(),StandardCharsets.UTF_8))){
                    out.write(req.toString());out.newLine();out.flush();req.remove("Password");req.remove("KeyPEM");
                    String line;while(!cancelled&&(line=in.readLine())!=null){
                        JSONObject event=new JSONObject(line);String kind=event.getString("type"),val=event.getString("value");
                        if("progress".equals(kind))a.runOnUiThread(()->{if(!cancelled)progress.setMessage(val);});
                        else if("installed".equals(kind)){a.runOnUiThread(()->{if(!a.isDestroyed())relays.installed(val);});return;}
                        else if("error".equals(kind))throw new IOException(val);
                        else if("host_key".equals(kind)||"sudo".equals(kind)||"key_password".equals(kind)){
                            String answer=ask(kind,val);if(answer==null)return;
                            out.write(new JSONObject().put("Value",answer).toString());out.newLine();out.flush();
                        }else throw new IOException("Неизвестный ответ установщика");
                    }
                    if(!cancelled)throw new IOException("Установщик завершился без подтверждения");
                }
            }catch(Exception e){if(!cancelled)throw e;}
            finally{req.remove("Password");req.remove("KeyPEM");Process p=child;if(p!=null)p.destroyForcibly();child=null;payload.delete();a.runOnUiThread(()->{if(progress!=null)progress.dismiss();});}
        });
    }
}
