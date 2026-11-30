package org.p2pmessenger.app;

import android.content.*;
import android.graphics.*;
import android.net.Uri;
import android.text.*;
import android.text.method.LinkMovementMethod;
import android.text.util.Linkify;
import android.view.*;
import android.widget.*;
import org.json.*;
import java.time.*;
import java.time.format.*;
import java.util.*;

final class ConversationAdapter extends BaseAdapter {
    private final MainActivity a;
    private List<JSONObject> rows = Collections.emptyList();
    private String signature = "";
    ConversationAdapter(MainActivity activity) { a = activity; }
    public int getCount() { return rows.size(); }
    public JSONObject getItem(int index) { return rows.get(index); }
    public long getItemId(int index) { return index; }
    public int getViewTypeCount() { return 2; }
    public int getItemViewType(int i) { return getItem(i).has("file_id") ? 1 : 0; }

    static boolean complete(JSONObject row) {
        String status = row.optString("status");
        return "stored".equals(status) || "delivered".equals(status);
    }
    static long transferred(JSONObject r) {
        if (complete(r)) return r.optLong("size");
        return r.optString("status").startsWith("import_") ? 0 : Math.max(r.optLong("progress"),r.optLong("transferred"));
    }
    static Instant time(JSONObject r) {
        JSONObject m = r.optJSONObject("message");
        for (String v : new String[]{r.optString("completed_at"),r.optString("time"),r.optString("local_time"),m==null?"":m.optString("timestamp")}) {
            try { return Instant.parse(v); } catch (DateTimeException ignored) {}
        }
        return Instant.EPOCH;
    }
    static String date(JSONObject r) {
        Instant t = time(r);
        if (Instant.EPOCH.equals(t)) return "";
        ZonedDateTime local=t.atZone(ZoneId.systemDefault());LocalDate today=LocalDate.now();
        String clock=local.format(DateTimeFormatter.ofLocalizedTime(FormatStyle.SHORT));
        if(local.toLocalDate().equals(today))return "Сегодня, "+clock;
        if(local.toLocalDate().equals(today.minusDays(1)))return "Вчера, "+clock;
        return local.format(DateTimeFormatter.ofLocalizedDateTime(FormatStyle.SHORT));
    }
    static String dates(JSONObject row) {
        StringBuilder result=new StringBuilder();
        for(String field:new String[]{"time","started_at","completed_at"}){
            try {
                Instant time=Instant.parse(row.getString(field));
                String label=field.equals("time")?"Добавлено":field.equals("started_at")?"Начато":
                    "in".equals(row.optString("direction"))?"Получено":"Доставлено";
                if(result.length()>0)result.append("\n");
                result.append(label).append("  ").append(DateTimeFormatter.ofLocalizedDateTime(FormatStyle.MEDIUM)
                    .withZone(ZoneId.systemDefault()).format(time));
            } catch(JSONException|DateTimeException ignored){}
        }
        return result.length()==0?"Время не записано":result.toString();
    }
    static final Comparator<JSONObject> ORDER = Comparator.comparing(ConversationAdapter::time)
        .thenComparing(r -> r.optString("file_id",r.optString("message_id")));
    boolean replace(List<JSONObject> next) {
        String key = new JSONArray(next).toString();
        if (signature.equals(key)) return false;
        signature = key;
        rows = next;
        notifyDataSetChanged();
        return true;
    }
    private class Card {
        final LinearLayout outer=a.column(), box=a.column(), actions=a.row();
        final TextView name=a.text("",16,MainActivity.INK), meta=a.text("",12,MainActivity.MUTED);
        final ProgressBar bar=new ProgressBar(a,null,android.R.attr.progressBarStyleHorizontal);
        final ImageView image=new ImageView(a);
        JSONObject record;
        Card(boolean file) {
            outer.setPadding(0,a.dp(3),0,a.dp(3));box.setPadding(a.dp(12),a.dp(8),a.dp(12),a.dp(6));
            outer.addView(box);outer.setTag(this);
            if(file){
                image.setScaleType(ImageView.ScaleType.CENTER_CROP);
                box.addView(image,new LinearLayout.LayoutParams(-1,a.dp(96)));
                name.setTypeface(null,Typeface.BOLD);name.setMaxLines(3);
            }
            box.addView(name);box.addView(meta);
            if(file){bar.setMax(1000);bar.setProgressTintList(android.content.res.ColorStateList.valueOf(MainActivity.BLUE));box.addView(bar);}
            box.addView(actions);
            View.OnLongClickListener hold=v->{options();return true;};
            box.setOnLongClickListener(hold);name.setOnLongClickListener(hold);
            if(file)box.setOnClickListener(v->options());
        }
        void options(){if(record.has("file_id"))a.fileMenu(record);else a.removeMessage(record);}
        Button action(String label,Runnable run){
            Button b=a.button(label,false,run);b.setTextSize(12);
            LinearLayout.LayoutParams p=new LinearLayout.LayoutParams(-2,a.dp(42));p.rightMargin=a.dp(4);actions.addView(b,p);return b;
        }
    }
    public View getView(int i,View old,ViewGroup parent) {
        boolean file=getItemViewType(i)==1;
        Card c=old==null?new Card(file):(Card)old.getTag();
        JSONObject r=getItem(i);c.record=r;
        boolean own="out".equals(r.optString("direction"));
        c.outer.setGravity(own?Gravity.END:Gravity.START);
        c.outer.setPadding(own?a.dp(22):0,a.dp(3),own?0:a.dp(22),a.dp(3));
        c.box.setBackground(a.shape(own?0xffffefdF:android.graphics.Color.WHITE,14));
        c.actions.removeAllViews();
        if(file){
            String name=r.optString("name");c.name.setText(name);
            String status=r.optString("status");
            boolean finished=complete(r),cancelled=status.endsWith("cancelled");
            long size=r.optLong("size"),done=transferred(r);
            int percent=size>0?(int)Math.min(100,100.0*done/size):0;
            String info=(own?"↑ ":"↓ ")+MainActivity.state(status)+" · "+MainActivity.bytes(size);
            if(finished && r.optString("completed_at").isEmpty() && !date(r).isEmpty()) info+=" · добавлено";
            if(!date(r).isEmpty())info+=" · "+date(r);
            if(!finished&&!cancelled){
                if(status.startsWith("import_")) info+=" · подготовлено "+MainActivity.bytes(r.optLong("transferred"));
                else {info+=" · "+percent+"%";double speed=r.optDouble("bytes_per_second");if(speed>0)info+=" · "+MainActivity.bytes(speed)+"/с";}
            }
            String err=r.optString("error");c.meta.setText(info+(err.isEmpty()?"":"\n"+err));
            c.bar.setVisibility(finished||cancelled?View.GONE:View.VISIBLE);c.bar.setProgress(percent*10);
            Uri uri=TransferProvider.uri(a,r);a.previews.bind(c.image,uri,name);
            if(uri!=null && finished){c.action("Открыть",()->a.openFile(r,false));c.action("Поделиться",()->a.openFile(r,true));}
            else c.action("Действия",()->a.fileMenu(r));
        }else{
            JSONObject msg=r.optJSONObject("message");String value=msg==null?"":msg.optString("text");
            List<String> relays=RelayScreen.parse(value);
            c.name.setMovementMethod(null);
            if(relays.isEmpty()){
                SpannableString body=new SpannableString(value);
                Linkify.addLinks(body, android.util.Patterns.WEB_URL, null,
                    (s,start,end)->s.subSequence(start,end).toString().matches("(?is)^https?://.+"),null);
                c.name.setText(body);c.name.setMovementMethod(LinkMovementMethod.getInstance());
                c.name.setLinkTextColor(MainActivity.BLUE);
            } else {
                c.name.setText(a.relays.summary(relays));
                if(!own){
                    boolean added=a.relays.configured(relays), adding=a.relays.adding(relays);
                    c.action(added?"Добавлено":adding?"Добавляем…":"Добавить relay",()->a.relays.receive(relays)).setEnabled(!added&&!adding);
                }
            }
            c.meta.setText((own?"Вы · ":"")+date(r)+" · "+MainActivity.state(r.optString("status")));
            c.action("Скопировать",()->a.copy("Сообщение",value));
            c.action("⋯",()->a.removeMessage(r));
        }
        return c.outer;
    }
}
