package com.otutom.notes.core;

import java.io.IOException;
import java.io.InputStream;
import java.util.concurrent.LinkedBlockingQueue;

/**
 * Vstupní proud z bloků (BLE): pořadí zachovává jako spojitý bajtový tok. Po {@link #eof()}
 * vrací konec už každé další čtení – {@link Wire#readInt} čte po bajtech a čekalo by navždy.
 */
public final class ChunkInput extends InputStream {
    private static final byte[] EOF = new byte[0];
    private final LinkedBlockingQueue<byte[]> queue = new LinkedBlockingQueue<>();
    private byte[] current;
    private int pos;

    public void offer(byte[] b) {
        if (b != null && b.length > 0) queue.offer(b);
    }

    public void eof() {
        queue.offer(EOF);
    }

    @Override
    public int read() throws IOException {
        byte[] one = new byte[1];
        int n = read(one, 0, 1);
        return n < 0 ? -1 : (one[0] & 0xFF);
    }

    @Override
    public int read(byte[] b, int off, int len) throws IOException {
        if (b == null) throw new NullPointerException();
        if (off < 0 || len < 0 || off + len > b.length) throw new IndexOutOfBoundsException();
        if (len == 0) return 0;
        if (current == null) {
            byte[] next;
            try {
                next = queue.take();
            } catch (InterruptedException e) {
                Thread.currentThread().interrupt();
                throw new IOException("BLE čtení přerušeno");
            }
            if (next == EOF) {
                queue.offer(EOF);
                return -1;
            }
            current = next;
            pos = 0;
        }
        int n = Math.min(len, current.length - pos);
        System.arraycopy(current, pos, b, off, n);
        pos += n;
        if (pos >= current.length) current = null;
        return n;
    }

    @Override
    public int available() {
        byte[] c = current;
        return c == null ? 0 : c.length - pos;
    }
}
