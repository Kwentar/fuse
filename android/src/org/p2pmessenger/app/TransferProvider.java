package org.p2pmessenger.app;

import android.content.*;
import android.database.*;
import android.net.Uri;
import android.os.ParcelFileDescriptor;
import android.provider.OpenableColumns;
import android.webkit.MimeTypeMap;
import java.io.*;
import java.util.*;
import org.json.JSONObject;

/** Read grants expose a single staged document. The source picker URI is never shared. */
public final class TransferProvider extends ContentProvider {

    static Uri uri(Context context, JSONObject row) {
        String exported = row.optString("export_path");
        if ("in".equals(row.optString("direction")))
            return exported.startsWith("content://") ? Uri.parse(exported) : null;
        if (row.optString("path").isEmpty()) return null;
        if (!new File(row.optString("path")).isFile()) {
            String original = context.getSharedPreferences("import_queue",0).getString("source:"+row.optString("file_id"),"");
            return original.startsWith("content://") ? Uri.parse(original) : null;
        }
        return new Uri.Builder().scheme("content").authority(context.getPackageName()+".transfers")
            .appendPath(row.optString("file_id")).appendPath(row.optString("name")).build();
    }

    static String mime(String name) {
        int dot = name.lastIndexOf('.');
        String type = dot < 0 ? null : MimeTypeMap.getSingleton()
            .getMimeTypeFromExtension(name.substring(dot + 1).toLowerCase(Locale.ROOT));
        return type == null ? "application/octet-stream" : type;
    }

    private File resolve(Uri uri) throws FileNotFoundException {
        List<String> parts = uri.getPathSegments();
        if (parts.size() != 2) throw new FileNotFoundException();
        String id = parts.get(0), name = parts.get(1);
        try {
            if (!UUID.fromString(id).toString().equals(id) || !MediaFiles.safeName(name).equals(name))
                throw new FileNotFoundException();
            File base = new File(getContext().getFilesDir(), "outbox").getCanonicalFile();
            File file = new File(new File(base, id), name);
            if (!file.equals(file.getCanonicalFile()) || !file.isFile()) throw new FileNotFoundException();
            return file;
        } catch (IOException | IllegalArgumentException e) { throw new FileNotFoundException(); }
    }

    public boolean onCreate() { return true; }
    public String getType(Uri uri) { return mime(uri.getLastPathSegment()); }
    public ParcelFileDescriptor openFile(Uri uri, String mode) throws FileNotFoundException {
        if (!"r".equals(mode)) throw new FileNotFoundException();
        return ParcelFileDescriptor.open(resolve(uri), ParcelFileDescriptor.MODE_READ_ONLY);
    }
    public Cursor query(Uri uri, String[] projection, String sel, String[] args, String order) {
        String[] cols = projection == null ? new String[]{OpenableColumns.DISPLAY_NAME, OpenableColumns.SIZE} : projection;
        MatrixCursor cursor = new MatrixCursor(cols);
        try {
            File file = resolve(uri);
            MatrixCursor.RowBuilder row = cursor.newRow();
            for (String col : cols) row.add(OpenableColumns.DISPLAY_NAME.equals(col) ? file.getName() :
                OpenableColumns.SIZE.equals(col) ? file.length() : null);
        } catch (FileNotFoundException ignored) {}
        return cursor;
    }
    public Uri insert(Uri u, ContentValues v) { throw new UnsupportedOperationException(); }
    public int update(Uri u, ContentValues v, String s, String[] a) { throw new UnsupportedOperationException(); }
    public int delete(Uri u, String s, String[] a) { throw new UnsupportedOperationException(); }
}
