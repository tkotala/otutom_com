package com.otutom.notes.media;

import java.io.File;

public final class PreparedAttachment {
    public final File file;
    public final String name;
    public final String mime;
    public final long size;

    public PreparedAttachment(File file, String name, String mime, long size) {
        this.file = file;
        this.name = name;
        this.mime = mime;
        this.size = size;
    }
}
