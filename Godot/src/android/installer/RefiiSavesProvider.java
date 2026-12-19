package com.godot.game.refii;

import android.content.Context;
import android.content.pm.ApplicationInfo;
import android.database.Cursor;
import android.database.MatrixCursor;
import android.net.Uri;
import android.os.CancellationSignal;
import android.os.ParcelFileDescriptor;
import android.provider.DocumentsContract;
import android.provider.DocumentsContract.Document;
import android.provider.DocumentsContract.Root;
import android.provider.DocumentsProvider;
import android.webkit.MimeTypeMap;
import java.io.File;
import java.io.FileNotFoundException;
import java.io.IOException;
import java.util.ArrayList;
import java.util.List;

/**
 * Shows the save folder (files/runtime/assets/saves, the app's private storage) in Android's Files
 * app, so players can copy saves in and out the way they would on a desktop. Only Android's own
 * document UI can query it (MANAGE_DOCUMENTS); another app only ever sees a file the player picks
 * for it. Nothing outside the save folder is reachable.
 */
public final class RefiiSavesProvider extends DocumentsProvider {
    /** The root's document id; a folder inside it is "saves/" plus its path from the save folder. */
    static final String ROOT_ID = "saves";

    private static final String[] ROOT_COLUMNS = { Root.COLUMN_ROOT_ID, Root.COLUMN_FLAGS, Root.COLUMN_ICON,
            Root.COLUMN_TITLE, Root.COLUMN_SUMMARY, Root.COLUMN_DOCUMENT_ID, Root.COLUMN_AVAILABLE_BYTES };
    private static final String[] DOCUMENT_COLUMNS = { Document.COLUMN_DOCUMENT_ID, Document.COLUMN_MIME_TYPE,
            Document.COLUMN_DISPLAY_NAME, Document.COLUMN_LAST_MODIFIED, Document.COLUMN_FLAGS, Document.COLUMN_SIZE };

    /** This app's authority: the package name plus ".saves", so side-by-side builds don't collide. */
    static String authority(Context context) { return context.getPackageName() + ".saves"; }

    /** The save folder, the same one Engine_AppRoot.SavesDirectory names on the C# side. */
    static File savesFolder(Context context) {
        return new File(context.getFilesDir(), "runtime/assets/saves");
    }

    @Override public boolean onCreate() { return true; }

    @Override public Cursor queryRoots(String[] projection) {
        Context context = getContext();
        savesFolder(context).mkdirs();
        ApplicationInfo app = context.getApplicationInfo();
        MatrixCursor result = new MatrixCursor(projection != null ? projection : ROOT_COLUMNS);
        result.newRow()
                .add(Root.COLUMN_ROOT_ID, ROOT_ID)
                .add(Root.COLUMN_FLAGS, Root.FLAG_SUPPORTS_CREATE | Root.FLAG_SUPPORTS_IS_CHILD | Root.FLAG_LOCAL_ONLY)
                .add(Root.COLUMN_ICON, app.icon)
                .add(Root.COLUMN_TITLE, app.loadLabel(context.getPackageManager()).toString())
                .add(Root.COLUMN_SUMMARY, "Saves")
                .add(Root.COLUMN_DOCUMENT_ID, ROOT_ID)
                .add(Root.COLUMN_AVAILABLE_BYTES, context.getFilesDir().getUsableSpace());
        return result;
    }

    @Override public Cursor queryDocument(String documentId, String[] projection) throws FileNotFoundException {
        MatrixCursor result = new MatrixCursor(projection != null ? projection : DOCUMENT_COLUMNS);
        addRow(result, documentId, fileFor(documentId));
        return result;
    }

    @Override public Cursor queryChildDocuments(String parentId, String[] projection, String sortOrder)
            throws FileNotFoundException {
        File parent = fileFor(parentId);
        MatrixCursor result = new MatrixCursor(projection != null ? projection : DOCUMENT_COLUMNS);
        File[] children = parent.listFiles();
        if (children != null)
            for (File child : children) addRow(result, parentId + "/" + child.getName(), child);
        result.setNotificationUri(getContext().getContentResolver(),
                DocumentsContract.buildChildDocumentsUri(authority(getContext()), parentId));
        return result;
    }

    @Override public ParcelFileDescriptor openDocument(String documentId, String mode, CancellationSignal signal)
            throws FileNotFoundException {
        File file = fileFor(documentId);
        if (file.isDirectory()) throw new FileNotFoundException("A folder: " + documentId);
        return ParcelFileDescriptor.open(file, ParcelFileDescriptor.parseMode(mode));
    }

    @Override public String createDocument(String parentId, String mimeType, String displayName)
            throws FileNotFoundException {
        File parent = fileFor(parentId);
        if (!parent.isDirectory()) throw new FileNotFoundException("Not a folder: " + parentId);
        String name = safeName(displayName);
        File file = new File(parent, name);
        for (int n = 2; file.exists(); n++) file = new File(parent, numbered(name, n, mimeType));
        try {
            boolean made = Document.MIME_TYPE_DIR.equals(mimeType) ? file.mkdir() : file.createNewFile();
            if (!made) throw new FileNotFoundException("Could not create " + file.getName());
        } catch (IOException error) {
            throw new FileNotFoundException(error.getMessage());
        }
        changed(parentId);
        return parentId + "/" + file.getName();
    }

    @Override public void deleteDocument(String documentId) throws FileNotFoundException {
        if (ROOT_ID.equals(documentId)) throw new FileNotFoundException("The save folder itself stays");
        File file = fileFor(documentId);
        if (!deleteTree(file)) throw new FileNotFoundException("Could not delete " + file.getName());
        changed(parentOf(documentId));
    }

    @Override public String renameDocument(String documentId, String displayName) throws FileNotFoundException {
        if (ROOT_ID.equals(documentId)) throw new FileNotFoundException("The save folder itself stays");
        File file = fileFor(documentId);
        File renamed = new File(file.getParentFile(), safeName(displayName));
        if (renamed.exists() || !file.renameTo(renamed))
            throw new FileNotFoundException("Could not rename " + file.getName());
        String parentId = parentOf(documentId);
        changed(parentId);
        return parentId + "/" + renamed.getName();
    }

    @Override public boolean isChildDocument(String parentId, String documentId) {
        return documentId.startsWith(parentId + "/");
    }

    /** The folders from the root (or {@code parentId}) down to a document: how the Files app opens a folder inside. */
    @Override public DocumentsContract.Path findDocumentPath(String parentId, String childId) throws FileNotFoundException {
        fileFor(childId);
        String top = parentId != null ? parentId : ROOT_ID;
        if (!top.equals(childId) && !isChildDocument(top, childId))
            throw new FileNotFoundException(childId + " is not inside " + top);
        List<String> path = new ArrayList<>();
        for (String at = childId; ; at = parentOf(at)) {
            path.add(0, at);
            if (at.equals(top)) break;
        }
        return new DocumentsContract.Path(parentId != null ? null : ROOT_ID, path);
    }

    @Override public String getDocumentType(String documentId) throws FileNotFoundException {
        return mimeType(fileFor(documentId));
    }

    /** The file a document id names, refusing anything that resolves outside the save folder. */
    private File fileFor(String documentId) throws FileNotFoundException {
        try {
            File root = savesFolder(getContext()).getCanonicalFile();
            if (ROOT_ID.equals(documentId)) {
                root.mkdirs();
                return root;
            }
            if (documentId == null || !documentId.startsWith(ROOT_ID + "/"))
                throw new FileNotFoundException("Not in the save folder: " + documentId);
            File file = new File(root, documentId.substring(ROOT_ID.length() + 1)).getCanonicalFile();
            if (!file.getPath().startsWith(root.getPath() + File.separator))
                throw new FileNotFoundException("Not in the save folder: " + documentId);
            if (!file.exists()) throw new FileNotFoundException("Missing: " + documentId);
            return file;
        } catch (IOException error) {
            throw new FileNotFoundException(error.getMessage());
        }
    }

    private static void addRow(MatrixCursor cursor, String documentId, File file) {
        boolean folder = file.isDirectory();
        int flags = Document.FLAG_SUPPORTS_DELETE | Document.FLAG_SUPPORTS_RENAME
                | (folder ? Document.FLAG_DIR_SUPPORTS_CREATE : Document.FLAG_SUPPORTS_WRITE);
        if (ROOT_ID.equals(documentId)) flags = Document.FLAG_DIR_SUPPORTS_CREATE;
        cursor.newRow()
                .add(Document.COLUMN_DOCUMENT_ID, documentId)
                .add(Document.COLUMN_MIME_TYPE, mimeType(file))
                .add(Document.COLUMN_DISPLAY_NAME, file.getName())
                .add(Document.COLUMN_LAST_MODIFIED, file.lastModified())
                .add(Document.COLUMN_FLAGS, flags)
                .add(Document.COLUMN_SIZE, folder ? null : file.length());
    }

    private static String mimeType(File file) {
        if (file.isDirectory()) return Document.MIME_TYPE_DIR;
        String name = file.getName();
        int dot = name.lastIndexOf('.');
        String type = dot < 0 ? null
                : MimeTypeMap.getSingleton().getMimeTypeFromExtension(name.substring(dot + 1).toLowerCase());
        return type != null ? type : "application/octet-stream";
    }

    /** A plain file name: no folder separators, and never "." or "..". */
    private static String safeName(String name) throws FileNotFoundException {
        String clean = name == null ? "" : name.replace('/', '_').replace('\0', '_').trim();
        if (clean.isEmpty() || clean.equals(".") || clean.equals(".."))
            throw new FileNotFoundException("Not a usable name: " + name);
        return clean;
    }

    /** "name (2)" for a folder or a file without an extension Android added, else "name (2).ext". */
    private static String numbered(String name, int n, String mimeType) {
        int dot = name.lastIndexOf('.');
        if (Document.MIME_TYPE_DIR.equals(mimeType) || dot <= 0) return name + " (" + n + ")";
        return name.substring(0, dot) + " (" + n + ")" + name.substring(dot);
    }

    private static String parentOf(String documentId) {
        int slash = documentId.lastIndexOf('/');
        return slash < 0 ? ROOT_ID : documentId.substring(0, slash);
    }

    private static boolean deleteTree(File file) {
        File[] children = file.isDirectory() ? file.listFiles() : null;
        if (children != null) for (File child : children) if (!deleteTree(child)) return false;
        return file.delete();
    }

    private void changed(String parentId) {
        Context context = getContext();
        context.getContentResolver().notifyChange(
                DocumentsContract.buildChildDocumentsUri(authority(context), parentId), null, false);
    }
}
