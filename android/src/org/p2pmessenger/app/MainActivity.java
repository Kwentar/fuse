package org.p2pmessenger.app;

import android.Manifest;
import android.app.*;
import android.content.*;
import android.content.pm.PackageManager;
import android.graphics.Color;
import android.graphics.Typeface;
import android.graphics.drawable.GradientDrawable;
import android.net.Uri;
import android.os.*;
import android.view.*;
import android.widget.*;
import org.json.*;
import java.io.*;
import java.nio.charset.StandardCharsets;
import java.util.*;
import java.util.concurrent.*;

public final class MainActivity extends Activity {
    static final int BLUE=0xffa94318,GREEN=0xff216a48,INK=0xff27241f,MUTED=0xff655e56,BG=0xfffaf7f3;
    private Engine engine;
    RelayScreen relays; Previews previews; private TextView recent,batchInfo; private boolean firstHistory;
    private final Map<String,String> drafts=new HashMap<>();
    private final ExecutorService worker=Executors.newFixedThreadPool(3);
    private final Handler ui=new Handler(Looper.getMainLooper());
    private LinearLayout root;private FrameLayout content;private TextView title,subtitle,rates;private Button back;
    private ListView contactList,messageList,fileList;private ConversationAdapter messageAdapter,fileAdapter;private EditText input;
    private List<JSONObject> contacts=new ArrayList<>(),allFiles=new ArrayList<>();
    private String ownID="",peer="",peerName="",page="contacts",pickPeer="",lastHistory="";
    private boolean fileTab,allChats,visible,closed,polling,sending;
    private long lastUp,lastDown,lastRate=System.nanoTime();
    private final ArrayList<String> shared=new ArrayList<>();
    private final Runnable tick=new Runnable(){public void run(){if(visible){poll();ui.postDelayed(this,1000);}}};
    interface Work{void run()throws Exception;}
    void background(Work w){worker.execute(()->{try{w.run();}catch(Exception e){runOnUiThread(()->error(e.getMessage()));}});}
    int dp(int v){return (int)(v*getResources().getDisplayMetrics().density+0.5f);}
    GradientDrawable shape(int color,int radius){GradientDrawable d=new GradientDrawable();d.setColor(color);d.setCornerRadius(dp(radius));return d;}
    TextView text(String s,int size,int color){TextView t=new TextView(this);t.setText(s);t.setTextSize(size);t.setTextColor(color);return t;}
    LinearLayout column(){LinearLayout l=new LinearLayout(this);l.setOrientation(LinearLayout.VERTICAL);return l;}
    LinearLayout row(){LinearLayout l=new LinearLayout(this);l.setGravity(Gravity.CENTER_VERTICAL);return l;}
    Button button(String s,boolean primary,Runnable click){Button b=new Button(this);b.setText(s);b.setAllCaps(false);b.setTextSize(13);b.setTextColor(primary?Color.WHITE:BLUE);b.setBackground(shape(primary?BLUE:0xfffae9dc,12));b.setMinHeight(dp(42));b.setMinimumHeight(dp(42));b.setPadding(dp(12),dp(6),dp(12),dp(6));b.setOnClickListener(v->click.run());return b;}
    void flex(LinearLayout row,View v){LinearLayout.LayoutParams p=new LinearLayout.LayoutParams(0,dp(44),1);p.setMargins(dp(3),dp(4),dp(3),dp(4));row.addView(v,p);}
    void error(String s){if(!closed&&!isFinishing())new AlertDialog.Builder(this).setTitle("fuse").setMessage(s==null?"Не удалось выполнить действие":s).setPositiveButton("OK",null).show();}

    @Override public void onCreate(Bundle state){
        super.onCreate(state);engine=new Engine(this);previews=new Previews(this);relays=new RelayScreen(this,engine);
        getWindow().setSoftInputMode(WindowManager.LayoutParams.SOFT_INPUT_ADJUST_RESIZE);
        getWindow().getDecorView().setSystemUiVisibility(View.SYSTEM_UI_FLAG_LIGHT_STATUS_BAR|View.SYSTEM_UI_FLAG_LIGHT_NAVIGATION_BAR);
        root=column();root.setBackgroundColor(BG);root.setPadding(dp(12),dp(10),dp(12),dp(8));setContentView(root);
        root.setOnApplyWindowInsetsListener((v,insets)->{v.setPadding(dp(12),dp(8)+insets.getSystemWindowInsetTop(),dp(12),dp(6)+insets.getSystemWindowInsetBottom());return insets;});
        LinearLayout head=row();back=button("‹",false,this::showContacts);back.setContentDescription("Назад к чатам");head.addView(back,new LinearLayout.LayoutParams(dp(44),dp(44)));
        LinearLayout heading=column();heading.setPadding(dp(12),dp(8),dp(8),dp(8));title=text("fuse",23,INK);title.setTypeface(null,Typeface.BOLD);title.setMaxLines(1);title.setEllipsize(android.text.TextUtils.TruncateAt.END);subtitle=text("Прямой обмен файлами",12,MUTED);heading.addView(title);heading.addView(subtitle);head.addView(heading,new LinearLayout.LayoutParams(0,dp(72),1));Button menu=button("⋮",false,this::menu);head.addView(menu,new LinearLayout.LayoutParams(dp(44),dp(44)));root.addView(head);
        rates=text("Сеть остановлена",13,MUTED);rates.setPadding(dp(14),dp(10),dp(14),dp(10));rates.setBackground(shape(Color.WHITE,12));root.addView(rates,new LinearLayout.LayoutParams(-1,dp(42)));
        content=new FrameLayout(this);LinearLayout.LayoutParams cp=new LinearLayout.LayoutParams(-1,0,1);cp.setMargins(0,dp(12),0,0);root.addView(content,cp);
        recent=text("",13,INK);recent.setSingleLine();recent.setEllipsize(android.text.TextUtils.TruncateAt.END);recent.setPadding(dp(12),dp(8),dp(12),dp(8));recent.setBackground(shape(Color.WHITE,12));recent.setOnClickListener(v->showFiles());root.addView(recent);recent.setVisibility(View.GONE);
        LinearLayout nav=row();flex(nav,button("Чаты",false,this::showContacts));flex(nav,button("Все файлы",false,this::showFiles));flex(nav,button("Relay",false,()->relays.show()));root.addView(nav);
        if(state!=null){peer=state.getString("peer","");peerName=state.getString("peerName","");pickPeer=state.getString("pickPeer","");}
        if(Build.VERSION.SDK_INT>=33&&checkSelfPermission(Manifest.permission.POST_NOTIFICATIONS)!=PackageManager.PERMISSION_GRANTED)requestPermissions(new String[]{Manifest.permission.POST_NOTIFICATIONS},1);
        readShare(getIntent());
        if(engine.exists()){showContacts();background(()->{loadIdentity();runOnUiThread(this::connect);});}else showRegistration();
    }
    @Override protected void onNewIntent(Intent i){super.onNewIntent(i);setIntent(i);readShare(i);if(engine.exists())showContacts();}
    private void readShare(Intent i){if(i==null)return;String action=i.getAction();if(Intent.ACTION_SEND_MULTIPLE.equals(action)){ArrayList<Uri> values=i.getParcelableArrayListExtra(Intent.EXTRA_STREAM);if(values!=null)for(Uri u:values)if("content".equals(u.getScheme()))shared.add(u.toString());}else if(Intent.ACTION_SEND.equals(action)){Uri u=i.getParcelableExtra(Intent.EXTRA_STREAM);if(u!=null&&"content".equals(u.getScheme()))shared.add(u.toString());}i.setAction(null);}
    @Override protected void onSaveInstanceState(Bundle b){b.putString("peer",peer);b.putString("peerName",peerName);b.putString("pickPeer",pickPeer);super.onSaveInstanceState(b);}
    @Override protected void onResume(){super.onResume();visible=true;ui.post(tick);}
    @Override protected void onPause(){visible=false;ui.removeCallbacks(tick);super.onPause();}
    @Override protected void onDestroy(){closed=true;relays.installer.close();previews.close();worker.shutdown();super.onDestroy();}
    @Override public void onBackPressed(){if(!page.equals("contacts"))showContacts();else super.onBackPressed();}

    private void showRegistration(){
        page="register";back.setVisibility(View.GONE);content.removeAllViews();LinearLayout box=column();box.setGravity(Gravity.CENTER_VERTICAL);box.setPadding(dp(16),dp(24),dp(16),dp(24));TextView hero=text("Ваши файлы.\nНапрямую.",30,INK);hero.setTypeface(null,Typeface.BOLD);box.addView(hero);TextView intro=text("Создайте постоянный ID, добавьте собеседника и отправляйте фото, видео и документы без сжатия.",16,MUTED);intro.setPadding(0,dp(16),0,dp(24));box.addView(intro);EditText name=new EditText(this);name.setSingleLine(true);name.setHint("Ваше имя");name.setText(getPreferences(0).getString("name","Мой профиль"));box.addView(name);
        Button create=button("Создать мой ID",true,()->{String value=name.getText().toString().trim();if(value.isEmpty()){error("Введите имя");return;}background(()->{engine.call("init");getPreferences(0).edit().putString("name",value).apply();loadIdentity();runOnUiThread(()->{showContacts();connect();});});});box.addView(create,new LinearLayout.LayoutParams(-1,dp(50)));content.addView(box,new FrameLayout.LayoutParams(-1,-1));
    }
    private void loadIdentity()throws Exception{String id=engine.first("id").getString("peer_id");runOnUiThread(()->ownID=id);}
    private void connect(){if(!engine.exists()){showRegistration();return;}try{NodeService.start(this);rates.setText("Подключаем сеть…");}catch(Exception e){error(e.getMessage());}}
    private void menu(){String[] items={"Мой ID — скопировать","Добавить контакт","Папка для входящих файлов","Подключиться","Остановить сеть","Relay-серверы"};new AlertDialog.Builder(this).setTitle("fuse").setItems(items,(d,w)->{switch(w){case 0:((ClipboardManager)getSystemService(CLIPBOARD_SERVICE)).setPrimaryClip(ClipData.newPlainText("Peer ID",ownID));Toast.makeText(this,"ID скопирован",Toast.LENGTH_SHORT).show();break;case 1:addContact();break;case 2:chooseDownloads();break;case 3:connect();break;case 5:relays.show();break;case 4:stopService(new Intent(this,NodeService.class));NodeService.notice="Сеть остановлена";break;}}).show();}
    private void showContacts(){if(!engine.exists()){showRegistration();return;}saveDraft();page="contacts";back.setVisibility(View.GONE);title.setText("fuse");subtitle.setTextColor(MUTED);subtitle.setText(shared.isEmpty()?"Чаты и файлы без сжатия":"Выберите получателя · файлов: "+shared.size());content.removeAllViews();LinearLayout box=column();Button add=button("＋ Новый контакт",false,this::addContact);box.addView(add,new LinearLayout.LayoutParams(-1,dp(46)));contactList=new ListView(this);contactList.setDivider(null);contactList.setBackgroundColor(BG);box.addView(contactList,new LinearLayout.LayoutParams(-1,0,1));content.addView(box,new FrameLayout.LayoutParams(-1,-1));renderContacts();}
    private void renderContacts(){
        if(contactList==null||!page.equals("contacts"))return;
        contactList.setAdapter(new BaseAdapter(){public int getCount(){return contacts.size();}public Object getItem(int p){return contacts.get(p);}public long getItemId(int p){return p;}public View getView(int p,View old,android.view.ViewGroup parent){JSONObject r=contacts.get(p);LinearLayout line=row();line.setPadding(dp(12),dp(14),dp(10),dp(14));String name=r.optString("name","?");TextView avatar=text(name.isEmpty()?"?":name.substring(0,1).toUpperCase(Locale.ROOT),20,Color.WHITE);avatar.setGravity(Gravity.CENTER);avatar.setBackground(shape(BLUE,20));line.addView(avatar,new LinearLayout.LayoutParams(dp(44),dp(44)));LinearLayout names=column();names.setPadding(dp(14),0,0,0);TextView n=text(name,17,INK);n.setTypeface(null,Typeface.BOLD);names.addView(n);names.addView(text("Нажмите, чтобы открыть чат",12,MUTED));line.addView(names);return line;}});
        contactList.setOnItemLongClickListener((p,v,index,id)->{copy("Peer ID",contacts.get(index).optString("peer_id"));return true;});
        contactList.setOnItemClickListener((p,v,index,id)->{JSONObject r=contacts.get(index);peer=r.optString("peer_id");peerName=r.optString("name");allChats=false;showChat(false);if(!shared.isEmpty()){ArrayList<String> uris=new ArrayList<>(shared);shared.clear();enqueue(uris,peer);}});
    }
    private void showChat(boolean files){
        saveDraft();if(peer.isEmpty()){showContacts();return;}page="chat";fileTab=files;allChats=false;back.setVisibility(View.VISIBLE);title.setText(peerName);subtitle.setText("Выбираем соединение");content.removeAllViews();LinearLayout layout=column();LinearLayout segmented=row();flex(segmented,button("Сообщения",!files,()->showChat(false)));flex(segmented,button("Файлы",files,()->showChat(true)));layout.addView(segmented);
        if(files){fileList=new ListView(this);fileAdapter=new ConversationAdapter(this);fileList.setAdapter(fileAdapter);fileList.setDivider(null);fileList.setOnItemClickListener((p,v,i,id)->fileMenu(fileAdapter.getItem(i)));layout.addView(fileList,new LinearLayout.LayoutParams(-1,0,1));attachBatch(layout);renderFiles();}
        else{messageList=new ListView(this);messageList.setDivider(null);messageList.setTranscriptMode(ListView.TRANSCRIPT_MODE_NORMAL);messageList.setStackFromBottom(true);messageAdapter=new ConversationAdapter(this);messageList.setAdapter(messageAdapter);layout.addView(messageList,new LinearLayout.LayoutParams(-1,0,1));firstHistory=true;LinearLayout composer=row();Button attach=button("＋",false,this::attachments);attach.setContentDescription("Прикрепить файл или relay");composer.addView(attach,new LinearLayout.LayoutParams(dp(46),dp(48)));input=new EditText(this);input.setTag(peer);input.setText(drafts.getOrDefault(peer,""));input.setHint("Сообщение…");input.setTextSize(16);input.setMaxLines(4);input.setInputType(android.text.InputType.TYPE_CLASS_TEXT|android.text.InputType.TYPE_TEXT_FLAG_MULTI_LINE|android.text.InputType.TYPE_TEXT_FLAG_CAP_SENTENCES);input.setBackground(shape(Color.WHITE,12));input.setPadding(dp(14),dp(10),dp(10),dp(10));composer.addView(input,new LinearLayout.LayoutParams(0,-2,1));Button send=button("↑",true,this::sendText);send.setContentDescription("Отправить сообщение");LinearLayout.LayoutParams sp=new LinearLayout.LayoutParams(dp(48),dp(48));sp.setMargins(dp(8),0,0,0);composer.addView(send,sp);layout.addView(composer);}
        if(files)layout.addView(button("Прикрепить…",false,this::attachments));content.addView(layout,new FrameLayout.LayoutParams(-1,-1));poll();
    }
    private void attachments(){
        new AlertDialog.Builder(this).setTitle("Прикрепить к сообщению")
            .setItems(new String[]{"Фото или видео","Документ","Relay-серверы"},(d,w)->{
                if(w==2)relays.share(peer);else pick(w==0);
            }).show();
    }
    private void saveDraft(){if(input!=null&&input.getTag()!=null){drafts.put(input.getTag().toString(),input.getText().toString());input=null;}}
    private void attachBatch(LinearLayout layout){
        batchInfo=text("",14,INK);batchInfo.setPadding(dp(12),dp(9),dp(12),dp(9));batchInfo.setBackground(shape(0xfffae9dc,12));
        batchInfo.setOnClickListener(v->batchMenu());layout.addView(batchInfo);batchInfo.setVisibility(View.GONE);
    }
    private void showFiles(){
        if(!engine.exists()){showRegistration();return;}saveDraft();page="files";allChats=true;back.setVisibility(View.VISIBLE);
        title.setText("Все файлы");subtitle.setTextColor(MUTED);subtitle.setText("Последние сверху");content.removeAllViews();
        LinearLayout layout=column();fileList=new ListView(this);fileAdapter=new ConversationAdapter(this);fileList.setAdapter(fileAdapter);
        fileList.setDivider(null);layout.addView(fileList,new LinearLayout.LayoutParams(-1,0,1));attachBatch(layout);
        content.addView(layout,new FrameLayout.LayoutParams(-1,-1));renderFiles();
    }
    private boolean ready(){if(peer.isEmpty()){error("Выберите контакт");return false;}if(!NodeService.running){error("Нажмите «Подключиться» в меню");return false;}return true;}
    private void addContact(){if(!NodeService.running){error("Сначала подключитесь к сети");return;}LinearLayout form=column();form.setPadding(dp(20),dp(8),dp(20),dp(8));EditText name=new EditText(this);name.setHint("Имя");form.addView(name);EditText id=new EditText(this);id.setHint("Peer ID собеседника");id.setMaxLines(3);form.addView(id);new AlertDialog.Builder(this).setTitle("Добавьте друг друга").setView(form).setNegativeButton("Отмена",null).setPositiveButton("Добавить",(d,w)->{String n=name.getText().toString().trim(),p=id.getText().toString().trim();background(()->{engine.call("add-contact",p,n.isEmpty()?p:n);runOnUiThread(this::poll);});}).show();}
    private void pick(boolean photos){if(!ready())return;pickPeer=peer;Intent i=photos?MediaFiles.picker():new Intent(Intent.ACTION_OPEN_DOCUMENT).addCategory(Intent.CATEGORY_OPENABLE).setType("*/*").putExtra(Intent.EXTRA_ALLOW_MULTIPLE,true);i.addFlags(Intent.FLAG_GRANT_READ_URI_PERMISSION|Intent.FLAG_GRANT_PERSISTABLE_URI_PERMISSION);try{startActivityForResult(i,10);}catch(ActivityNotFoundException e){error("На устройстве нет подходящего окна выбора файлов");}}
    private void enqueue(ArrayList<String> uris,String destination){if(uris.isEmpty())return;String batch=currentBatchID(destination);background(()->{for(String raw:uris)try{getContentResolver().takePersistableUriPermission(Uri.parse(raw),Intent.FLAG_GRANT_READ_URI_PERMISSION);}catch(SecurityException ignored){}for(int i=0;i<uris.size();i+=64){ArrayList<String> chunk=new ArrayList<>(uris.subList(i,Math.min(i+64,uris.size())));startForegroundService(new Intent(this,NodeService.class).setAction("import").putStringArrayListExtra("uris",chunk).putExtra("peer",destination).putExtra("batch",batch));}runOnUiThread(()->{Toast.makeText(this,"В очереди подготовки: "+uris.size(),Toast.LENGTH_LONG).show();if(page.equals("chat")&&peer.equals(destination))poll();});});}
    private void chooseDownloads(){new AlertDialog.Builder(this).setTitle("Входящие файлы").setMessage("По умолчанию всё автоматически сохраняется в Загрузки / P2PMessenger. Можно выбрать другую папку один раз. Уже существующие файлы не заменяются.").setNegativeButton("Закрыть",null).setPositiveButton("Выбрать папку",(d,w)->startActivityForResult(new Intent(Intent.ACTION_OPEN_DOCUMENT_TREE).addFlags(Intent.FLAG_GRANT_READ_URI_PERMISSION|Intent.FLAG_GRANT_WRITE_URI_PERMISSION|Intent.FLAG_GRANT_PERSISTABLE_URI_PERMISSION),12)).show();}
    @Override protected void onActivityResult(int request,int result,Intent data){super.onActivityResult(request,result,data);if(result!=RESULT_OK||data==null)return;if(request==RelayInstaller.PICK_KEY){relays.installer.selected(data.getData());return;}if(request==10){ArrayList<String> uris=new ArrayList<>();ClipData clip=data.getClipData();if(clip!=null)for(int i=0;i<clip.getItemCount();i++)uris.add(clip.getItemAt(i).getUri().toString());else if(data.getData()!=null)uris.add(data.getData().toString());enqueue(uris,pickPeer);}else if(request==12&&data.getData()!=null){Uri uri=data.getData();try{getContentResolver().takePersistableUriPermission(uri,Intent.FLAG_GRANT_READ_URI_PERMISSION|Intent.FLAG_GRANT_WRITE_URI_PERMISSION);DownloadsStore.folder(this,uri);Toast.makeText(this,"Папка сохранена",Toast.LENGTH_SHORT).show();}catch(Exception e){error(e.getMessage());}}}
    private void sendText(){if(sending||!ready()||input==null)return;String text=input.getText().toString(),target=peer;if(text.trim().isEmpty())return;if(text.getBytes(StandardCharsets.UTF_8).length>65536){error("Сообщение больше 64 КБ");return;}sending=true;EditText box=input;box.setEnabled(false);background(()->{try{engine.callInput(text,"send",target,"--stdin");runOnUiThread(()->{box.setText("");poll();});}finally{runOnUiThread(()->{sending=false;box.setEnabled(true);});}});}
    void toast(String message){if(!closed)Toast.makeText(this,message,Toast.LENGTH_SHORT).show();}
    void copy(String label,String value){((ClipboardManager)getSystemService(CLIPBOARD_SERVICE)).setPrimaryClip(ClipData.newPlainText(label,value));toast("Скопировано");}
    void removeMessage(JSONObject r){
        new AlertDialog.Builder(this).setTitle("Удалить сообщение у себя?").setNegativeButton("Отмена",null)
            .setPositiveButton("Удалить",(d,w)->background(()->{engine.call("delete-message",r.getString("message_id"));runOnUiThread(this::poll);})).show();
    }
    void openFile(JSONObject row,boolean share){
        Uri uri=TransferProvider.uri(this,row);if(uri==null){error("Файл ещё не сохранён");return;}
        try{
            try(android.os.ParcelFileDescriptor fd=getContentResolver().openFileDescriptor(uri,"r")){if(fd==null)throw new IOException();}
            String mime=TransferProvider.mime(row.optString("name"));Intent i=share?new Intent(Intent.ACTION_SEND).setType(mime).putExtra(Intent.EXTRA_STREAM,uri):new Intent(Intent.ACTION_VIEW).setDataAndType(uri,mime);
            i.setClipData(ClipData.newRawUri("Файл",uri));i.addFlags(Intent.FLAG_GRANT_READ_URI_PERMISSION);
            startActivity(share?Intent.createChooser(i,"Поделиться файлом"):i);
        }catch(ActivityNotFoundException e){error("На устройстве нет приложения для этого типа файла");}catch(Exception e){error("Локальная копия недоступна. Возможно, файл переместили или удалили.");}
    }
    private static boolean terminal(JSONObject r){return ConversationAdapter.complete(r)||r.optString("status").endsWith("cancelled");}
    void fileMenu(JSONObject r){
        List<String> labels=new ArrayList<>();List<Runnable> actions=new ArrayList<>();
        if(!terminal(r)&&"out".equals(r.optString("direction"))){
            boolean resume=r.optString("status").endsWith("paused")||r.optString("status").endsWith("failed");
            labels.add(resume?"Продолжить":"Пауза");actions.add(()->changeFiles(Collections.singletonList(r),resume?"resume":"pause"));
            labels.add("Отменить передачу");actions.add(()->confirmCancel(Collections.singletonList(r)));
        }
        if(ConversationAdapter.complete(r)&&"out".equals(r.optString("direction"))){
            labels.add("Освободить место");actions.add(()->new AlertDialog.Builder(this).setTitle("Удалить внутреннюю копию?")
                .setMessage("Карточка останется в чате. Оригинал останется в выбранной папке или галерее.")
                .setNegativeButton("Отмена",null).setPositiveButton("Удалить копию",(d,w)->background(()->{
                    File f=ownedOutgoing(r);if(f==null)throw new IOException("Внутренняя копия недоступна");
                    if(f.exists()&&!f.delete())throw new IOException("Не удалось удалить внутреннюю копию");
                    runOnUiThread(()->toast("Место освобождено"));
                })).show());
        }
        labels.add("Сведения о передаче");actions.add(()->new AlertDialog.Builder(this).setTitle(r.optString("name"))
            .setMessage(ConversationAdapter.dates(r)).setPositiveButton("Закрыть",null).show());
        labels.add("Удалить у себя");actions.add(()->removeFile(r));
        new AlertDialog.Builder(this).setTitle(r.optString("name")).setItems(labels.toArray(new String[0]),(d,w)->actions.get(w).run()).setNegativeButton("Закрыть",null).show();
    }
    private void removeFile(JSONObject r){
        CheckBox local=new CheckBox(this);local.setText("Также удалить локальную копию Fuse");local.setChecked(true);
        new AlertDialog.Builder(this).setTitle("Удалить файл из чата у себя?").setView(local).setNegativeButton("Отмена",null).setPositiveButton("Удалить",(d,w)->{
            boolean remove=local.isChecked();background(()->{
                String id=r.getString("file_id");NodeService svc=NodeService.current;if(svc==null)throw new IOException("Сеть остановлена");
                if(!svc.imports.action(id,remove?"forget-local":"forget")){
                    synchronized(svc.downloads){
                        if(remove)svc.downloads.deleteExport(r);
                        boolean owned="in".equals(r.optString("direction"))||ownedOutgoing(r)!=null;
                        if(remove&&owned)engine.call("delete-file",id,"--delete-local");else engine.call("delete-file",id);
                    }
                }
                runOnUiThread(this::poll);
            });
        }).show();
    }
    private void confirmCancel(List<JSONObject> rows){
        new AlertDialog.Builder(this).setTitle("Отменить передачу?").setMessage("Файлов: "+rows.size()+". Оригиналы останутся на устройстве.").setNegativeButton("Назад",null)
            .setPositiveButton("Отменить передачу",(d,w)->changeFiles(rows,"cancel")).show();
    }
    private File ownedOutgoing(JSONObject r)throws IOException{
        String id=r.optString("file_id"),name=r.optString("name");
        if(!"out".equals(r.optString("direction"))||!MediaFiles.safeName(name).equals(name))return null;
        try{if(!UUID.fromString(id).toString().equals(id))return null;}catch(IllegalArgumentException e){return null;}
        File expected=new File(new File(getFilesDir(),"outbox/"+id),name);
        return expected.equals(expected.getCanonicalFile())&&expected.getPath().equals(r.optString("path"))?expected:null;
    }
    private void changeFiles(List<JSONObject> rows,String action){background(()->{
        NodeService svc=NodeService.current;if(svc==null)throw new IOException("Сеть остановлена");
        for(JSONObject r:rows){if(terminal(r))continue;String id=r.getString("file_id");
            if(!svc.imports.action(id,action)){
                engine.call(action+"-file",id);
                if("cancel".equals(action)){
                    for(JSONObject result:engine.call("files",r.getString("peer_id"))){
                        if(id.equals(result.optString("file_id"))&&"cancelled".equals(result.optString("status"))){
                            File f=ownedOutgoing(result);if(f!=null&&f.exists()&&!f.delete())throw new IOException("Не удалось очистить копию");
                        }
                    }
                }
            }}
        runOnUiThread(this::poll);
    });}
    private List<JSONObject> currentBatch(String target){
        SharedPreferences pref=getSharedPreferences("import_queue",0);String id=pref.getString(target.isEmpty()?"latest":"latest:"+target,"");
        List<JSONObject> out=new ArrayList<>();for(JSONObject r:allFiles){
            if(!target.isEmpty()&&!target.equals(r.optString("peer_id")))continue;
            if(!"out".equals(r.optString("direction")))continue;
            String batch=pref.getString("batch:"+r.optString("file_id"),"");
            if(id.isEmpty()? !terminal(r) : id.equals(batch))out.add(r);
        }return out;
    }
    private String currentBatchID(String target){
        for(JSONObject r:currentBatch(target))if(!terminal(r)){
            String batch=getSharedPreferences("import_queue",0).getString("batch:"+r.optString("file_id"),"");
            if(!batch.isEmpty())return batch;
        }return UUID.randomUUID().toString();
    }
    private void batchMenu(){
        List<JSONObject> rows=currentBatch(allChats?"":peer);rows.removeIf(MainActivity::terminal);if(rows.isEmpty())return;
        new AlertDialog.Builder(this).setTitle("Текущая группа · "+rows.size()).setItems(new String[]{"Приостановить","Продолжить","Отменить передачу"},(d,w)->{
            if(w==2)confirmCancel(rows);else changeFiles(rows,w==0?"pause":"resume");
        }).show();
    }
    void refreshRelayCards(){
        if(!closed && page.equals("chat") && !fileTab && messageAdapter!=null)messageAdapter.notifyDataSetChanged();
    }
    void poll(){
        if(closed||polling||page.equals("register"))return;if(!NodeService.running){rates.setText(NodeService.notice);return;}polling=true;String selected=peer;boolean historyWanted=page.equals("chat")&&!fileTab;
        worker.execute(()->{try{
            JSONObject s=engine.first("status");List<JSONObject> c=engine.call("contacts"),f=engine.call("files"),m=historyWanted?engine.call("history",selected,"--limit","1000"):Collections.emptyList();
            NodeService svc=NodeService.current;JSONArray imports=svc==null?new JSONArray():svc.imports.snapshot();f.removeIf(r->r.optBoolean("hidden"));HashSet<String> known=new HashSet<>();for(JSONObject r:f){known.add(r.optString("file_id"));String exportError=DownloadsStore.error(this,r);if(!exportError.isEmpty())r.put("error",exportError);}
            for(int i=0;i<imports.length();i++){JSONObject q=imports.getJSONObject(i);if(known.contains(q.optString("id")))continue;JSONObject r=new JSONObject();r.put("file_id",q.optString("id")).put("peer_id",q.optString("peer")).put("name",q.optString("name")).put("direction","out").put("time",q.optString("time")).put("status","import_"+q.optString("state")).put("size",q.optLong("size")).put("transferred",q.optLong("copied")).put("error",q.optString("error"));f.add(r);}
            f.sort(ConversationAdapter.ORDER.reversed());
            List<JSONObject> timeline=new ArrayList<>();if(historyWanted){
                for(JSONObject r:m)if(!r.optBoolean("hidden")&&r.optJSONObject("message")!=null)timeline.add(r);
                for(JSONObject r:f)if(selected.equals(r.optString("peer_id")))timeline.add(r);
                timeline.sort(ConversationAdapter.ORDER);
            }
            runOnUiThread(()->{if(closed)return;boolean changed=!new JSONArray(contacts).toString().equals(new JSONArray(c).toString());contacts=c;if(changed)renderContacts();allFiles=f;renderFiles();recent.setVisibility(f.isEmpty()?View.GONE:View.VISIBLE);if(!f.isEmpty())recent.setText("Последний файл   "+f.get(0).optString("name")+"   ›");JSONObject tr=s.optJSONObject("transfers");long now=System.nanoTime();double elapsed=(now-lastRate)/1e9;if(tr!=null&&elapsed>0){long up=tr.optLong("uploaded"),down=tr.optLong("downloaded");rates.setText("↑ "+bytes(Math.max(0,up-lastUp)/elapsed)+"/с     ↓ "+bytes(Math.max(0,down-lastDown)/elapsed)+"/с");lastUp=up;lastDown=down;lastRate=now;}
                if(page.equals("chat")){JSONObject routes=s.optJSONObject("routes"),r=routes==null?null:routes.optJSONObject(peer);subtitle.setTextColor(r!=null&&"connected".equals(r.optString("stage"))&&"lan".equals(r.optString("route"))?GREEN:MUTED);subtitle.setText(r==null?"Маршрут ещё не выбран":route(r.optString("route"),r.optString("stage")));}
                if(relays.syncActive(s.optJSONObject("config")))refreshRelayCards();
                if(historyWanted&&selected.equals(peer)&&page.equals("chat")&&!fileTab&&messageAdapter!=null){boolean bottom=firstHistory||messageList.getLastVisiblePosition()>=messageAdapter.getCount()-1;
                    if(messageAdapter.replace(timeline)&&!timeline.isEmpty()){if(bottom)messageList.setSelection(timeline.size()-1);firstHistory=false;}}
            });
        }catch(Exception e){runOnUiThread(()->{if(!closed)rates.setText("Подключение: "+e.getMessage());});}finally{runOnUiThread(()->{polling=false;if(!closed&&page.equals("chat")&&!fileTab&&!selected.equals(peer))poll();});}});
    }
    private void renderFiles(){
        if(fileAdapter==null||!(page.equals("files")||page.equals("chat")&&fileTab))return;
        List<JSONObject> rows=new ArrayList<>();for(JSONObject r:allFiles)if(allChats||peer.equals(r.optString("peer_id")))rows.add(r);
        fileAdapter.replace(rows);List<JSONObject> batch=currentBatch(allChats?"":peer);
        long size=0,done=0;boolean active=false;for(JSONObject r:batch){size+=r.optLong("size");done+=Math.min(r.optLong("size"),ConversationAdapter.transferred(r));active|=!terminal(r);}
        if(batchInfo!=null){batchInfo.setVisibility(batch.isEmpty()?View.GONE:View.VISIBLE);batchInfo.setText("Группа · "+batch.size()+"    "+bytes(done)+" / "+bytes(size)+(active?"    ⋯":""));}
    }
    static String bytes(double n){String[] u={"Б","КБ","МБ","ГБ","ТБ"};int i=0;while(n>=1000&&i<4){n/=1000;i++;}return String.format(Locale.getDefault(),i==0?"%.0f %s":"%.1f %s",n,u[i]);}
    static String state(String s){switch(s){case "received":return "Получено";case "cancelled":case "import_cancelled":return "Отменено";case "import_paused":return "Подготовка на паузе";case "queued":return "В очереди";case "delivered":return "Доставлено";case "stored":return "Получено";case "preparing":return "Проверяем файл";case "connecting":return "Подключение";case "sending":return "Отправляется";case "receiving":return "Получается";case "paused":return "На паузе";case "reconnecting":return "Восстанавливаем связь";case "import_queued":return "Ожидает подготовки";case "import_copying":return "Копируем оригинал";case "import_failed":return "Не удалось подготовить";case "delivery_unknown":return "Нет подтверждения";default:return s;}}
    static String route(String r,String s){switch(s){case "trying_lan":return "Проверяем локальную сеть";case "negotiating":return "Согласуем соединение";case "trying_direct":return "Проверяем прямой канал";case "trying_relay":return "Подключаем relay";case "unreachable":case "disconnected":return "Нет соединения";}switch(r){case "lan":return "Локальная сеть";case "direct":return "Напрямую";case "relay":return "Через relay";default:return "Соединение ещё не выбрано";}}

}
