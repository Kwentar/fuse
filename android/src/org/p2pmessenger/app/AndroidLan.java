package org.p2pmessenger.app;

import android.content.Context;
import android.net.*;
import android.util.AtomicFile;
import java.io.*;
import java.nio.charset.StandardCharsets;
import java.util.TreeSet;

/** Supply the prefixes Android exposes to this UID, including when native netlink is restricted. */
final class AndroidLan {
    final ConnectivityManager cm;
    final AtomicFile snapshot;
    private boolean closed;
    private final ConnectivityManager.NetworkCallback callback=new ConnectivityManager.NetworkCallback(){
        public void onLinkPropertiesChanged(Network network,LinkProperties properties){refresh();}
        public void onLost(Network network){refresh();}
    };
    AndroidLan(Context c){
        cm=c.getSystemService(ConnectivityManager.class);
        snapshot=new AtomicFile(new File(c.getFilesDir(),"lan-prefixes"));
        refresh();
        cm.registerNetworkCallback(new NetworkRequest.Builder().addTransportType(NetworkCapabilities.TRANSPORT_WIFI)
            .addTransportType(NetworkCapabilities.TRANSPORT_ETHERNET).build(),callback);
    }
    private synchronized void refresh(){
        if(closed)return;
        TreeSet<String> prefixes=new TreeSet<>();
        for(Network n:cm.getAllNetworks()){
            NetworkCapabilities caps=cm.getNetworkCapabilities(n);
            if(caps==null||caps.hasTransport(NetworkCapabilities.TRANSPORT_VPN)||
                !(caps.hasTransport(NetworkCapabilities.TRANSPORT_WIFI)||caps.hasTransport(NetworkCapabilities.TRANSPORT_ETHERNET)))continue;
            LinkProperties props=cm.getLinkProperties(n);
            if(props!=null)for(LinkAddress link:props.getLinkAddresses()){
                if(link.getPrefixLength()>0&&!link.getAddress().isLoopbackAddress()&&!link.getAddress().isLinkLocalAddress())
                    prefixes.add(link.getAddress().getHostAddress()+"/"+link.getPrefixLength());
            }
        }
        FileOutputStream out=null;
        try{out=snapshot.startWrite();out.write(android.text.TextUtils.join("\n",prefixes).getBytes(StandardCharsets.US_ASCII));snapshot.finishWrite(out);}
        catch(IOException e){if(out!=null)snapshot.failWrite(out);}
    }
    synchronized void close(){closed=true;cm.unregisterNetworkCallback(callback);}
}
