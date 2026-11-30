package org.p2pmessenger.app;

import android.content.Context;
import android.net.nsd.*;
import android.os.*;
import org.json.*;
import java.net.*;
import java.nio.charset.StandardCharsets;
import java.util.*;
import java.util.concurrent.*;

/** Android DNS-SD speaks the same dnsaddr TXT format as the desktop libp2p clients. */
final class Nearby implements NsdManager.DiscoveryListener {
    private static final String TYPE="_p2pm._udp";
    private final NsdManager nsd;
    private final Engine engine;
    private final Handler main=new Handler(Looper.getMainLooper());
    private final ScheduledExecutorService network=Executors.newSingleThreadScheduledExecutor();
    private final LinkedHashMap<String,NsdServiceInfo> pending=new LinkedHashMap<>();
    private final Map<String,Hint> hints=new ConcurrentHashMap<>();
    private boolean resolving,browsing;
    private volatile boolean closed;
    private String advertised="";
    private NsdManager.RegistrationListener registration;
    private static final class Hint{
        final String peer,endpoint;long attempted;
        Hint(String peer,String endpoint){this.peer=peer;this.endpoint=endpoint;}
    }
    Nearby(Context c,Engine engine){
        nsd=c.getSystemService(NsdManager.class);this.engine=engine;
        network.scheduleWithFixedDelay(()->{if(NodeService.running&&!closed)try{update();}catch(Exception ignored){}},2,5,TimeUnit.SECONDS);
    }
    private void update()throws Exception{
        JSONObject status=engine.first("status");
        String id=status.getString("peer_id"),addr="";
        JSONArray local=status.optJSONArray("lan_addresses");
        if(local!=null)for(int i=0;i<local.length();i++){
            String s=local.getString(i);if(s.startsWith("/ip4/")){addr=s;break;}
        }
        String own=addr;main.post(()->{
            if(closed)return;
            if(!browsing){try{browsing=true;nsd.discoverServices(TYPE,NsdManager.PROTOCOL_DNS_SD,this);}catch(RuntimeException e){browsing=false;}}
            announce(own,id);
        });
        if(hints.isEmpty())return;
        Set<String> contacts=new HashSet<>();for(JSONObject r:engine.call("contacts"))contacts.add(r.optString("peer_id"));
        JSONObject routes=status.optJSONObject("routes");long now=SystemClock.elapsedRealtime();
        for(Hint h:hints.values()){
            if(closed||!contacts.contains(h.peer)||now-h.attempted<15000)continue;
            JSONObject r=routes==null?null:routes.optJSONObject(h.peer);
            if(r!=null&&"lan".equals(r.optString("route"))&&"connected".equals(r.optString("stage")))continue;
            h.attempted=now;
            try{engine.call("connect-lan",h.peer,h.endpoint);}catch(Exception ignored){}
        }
    }
    private void unregister(){
        if(registration!=null){try{nsd.unregisterService(registration);}catch(RuntimeException ignored){}registration=null;}
        advertised="";
    }
    private void announce(String address,String id){
        if(address.equals(advertised))return;unregister();if(address.isEmpty())return;
        String[] p=address.split("/");
        if(p.length!=5||!"tcp".equals(p[3]))return;
        NsdServiceInfo service=new NsdServiceInfo();service.setServiceType(TYPE);
        service.setServiceName("Fuse-"+id.substring(Math.max(0,id.length()-12)));service.setPort(Integer.parseInt(p[4]));
        service.setAttribute("dnsaddr",address+"/p2p/"+id);
        NsdManager.RegistrationListener listener=new NsdManager.RegistrationListener(){
            public void onServiceRegistered(NsdServiceInfo s){}
            public void onRegistrationFailed(NsdServiceInfo s,int code){main.post(()->{if(registration==this){registration=null;advertised="";}});}
            public void onServiceUnregistered(NsdServiceInfo s){}
            public void onUnregistrationFailed(NsdServiceInfo s,int code){}
        };
        try{registration=listener;advertised=address;nsd.registerService(service,NsdManager.PROTOCOL_DNS_SD,listener);}
        catch(RuntimeException e){registration=null;advertised="";}
    }
    public void onServiceFound(NsdServiceInfo service){main.post(()->{
        if(closed||pending.size()>=64)return;pending.put(service.getServiceName(),service);resolveNext();
    });}
    public void onServiceLost(NsdServiceInfo s){main.post(()->{pending.remove(s.getServiceName());hints.remove(s.getServiceName());});}
    public void onDiscoveryStarted(String s){}
    public void onDiscoveryStopped(String s){main.post(()->browsing=false);}
    public void onStartDiscoveryFailed(String s,int code){main.post(()->browsing=false);}
    public void onStopDiscoveryFailed(String s,int code){}
    private void resolveNext(){
        if(closed||resolving||pending.isEmpty())return;
        Iterator<NsdServiceInfo> iter=pending.values().iterator();NsdServiceInfo item=iter.next();iter.remove();resolving=true;
        try{nsd.resolveService(item,new NsdManager.ResolveListener(){
            public void onResolveFailed(NsdServiceInfo s,int code){main.post(()->{resolving=false;resolveNext();});}
            public void onServiceResolved(NsdServiceInfo s){main.post(()->{if(!closed)remember(s);resolving=false;resolveNext();});}
        });}catch(RuntimeException e){resolving=false;main.post(this::resolveNext);}
    }
    private void remember(NsdServiceInfo service){
        byte[] raw=service.getAttributes().get("dnsaddr");if(raw==null||raw.length>255||hints.size()>=128)return;
        String[] p=new String(raw,StandardCharsets.UTF_8).split("/");
        if(p.length!=7||!"tcp".equals(p[3])||!"p2p".equals(p[5]))return;
        InetAddress host=service.getHost();
        String ip=host==null?p[2]:host.getHostAddress();
        String endpoint=(ip.contains(":")?"["+ip+"]":ip)+":"+p[4];
        hints.put(service.getServiceName(),new Hint(p[6],endpoint));
    }
    void close(){
        closed=true;network.shutdownNow();unregister();
        if(browsing)try{nsd.stopServiceDiscovery(this);}catch(RuntimeException ignored){}
    }
}
