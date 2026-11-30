package org.p2pmessenger.app;

import android.content.*;
import android.graphics.*;
import android.media.MediaMetadataRetriever;
import android.net.Uri;
import android.os.*;
import android.util.*;
import android.view.View;
import android.widget.ImageView;
import java.io.*;
import java.util.*;
import java.util.concurrent.*;

final class Previews {
    private final Context context;
    private final ExecutorService worker=Executors.newFixedThreadPool(2);
    private final Handler main=new Handler(Looper.getMainLooper());
    private final LruCache<Uri,Bitmap> cache=new LruCache<Uri,Bitmap>(4*1024*1024){
        protected int sizeOf(Uri u,Bitmap b){return b.getAllocationByteCount();}
    };
    private final Map<Uri,List<java.lang.ref.WeakReference<ImageView>>> loading=new HashMap<>();
    Previews(Context context){this.context=context.getApplicationContext();}
    void close(){worker.shutdownNow();loading.clear();cache.evictAll();}
    void bind(ImageView image,Uri uri,String name){
        String type=TransferProvider.mime(name);
        image.setTag(uri);image.setImageDrawable(null);image.setVisibility(View.GONE);
        if(uri==null||!(type.startsWith("image/")||type.startsWith("video/")))return;
        Bitmap existing=cache.get(uri);
        if(existing!=null){image.setImageBitmap(existing);image.setVisibility(View.VISIBLE);return;}
        List<java.lang.ref.WeakReference<ImageView>> views=loading.get(uri);
        if(views!=null){views.add(new java.lang.ref.WeakReference<>(image));return;}
        views=new ArrayList<>();views.add(new java.lang.ref.WeakReference<>(image));loading.put(uri,views);
        worker.execute(()->{
            Bitmap b=load(uri,type);main.post(()->{
                List<java.lang.ref.WeakReference<ImageView>> waiting=loading.remove(uri);
                if(waiting==null||b==null)return;
                cache.put(uri,b);
                for(java.lang.ref.WeakReference<ImageView> ref:waiting){
                    ImageView v=ref.get();if(v!=null&&uri.equals(v.getTag())){v.setImageBitmap(b);v.setVisibility(View.VISIBLE);}
                }
            });
        });
    }
    private Bitmap load(Uri uri,String type){
        ContentResolver resolver=context.getContentResolver();
        try{
            if(Build.VERSION.SDK_INT>=29)try{return resolver.loadThumbnail(uri,new Size(384,192),null);}catch(IOException ignored){}
            if(type.startsWith("video/")){
                MediaMetadataRetriever m=new MediaMetadataRetriever();
                try{m.setDataSource(context,uri);return m.getScaledFrameAtTime(0,MediaMetadataRetriever.OPTION_CLOSEST_SYNC,320,180);}
                finally{m.release();}
            }
            BitmapFactory.Options o=new BitmapFactory.Options();o.inJustDecodeBounds=true;
            try(InputStream in=resolver.openInputStream(uri)){BitmapFactory.decodeStream(in,null,o);}
            if(o.outWidth<=0||o.outHeight<=0)return null;
            o.inSampleSize=1;while(Math.max(o.outWidth,o.outHeight)/o.inSampleSize>512)o.inSampleSize*=2;
            o.inJustDecodeBounds=false;
            try(InputStream in=resolver.openInputStream(uri)){return BitmapFactory.decodeStream(in,null,o);}
        }catch(Exception e){return null;}
    }
}
