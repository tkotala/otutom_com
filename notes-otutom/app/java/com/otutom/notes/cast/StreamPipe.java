package com.otutom.notes.cast;

import java.io.Closeable;
import java.io.EOFException;
import java.io.IOException;
import java.io.InputStream;
import java.io.OutputStream;

import com.otutom.notes.core.Wire;

/** Zprávy v proudu BLE: i32 délka + data, délka 0 = řádné zavření. */
final class StreamPipe implements Pipe {
    private final InputStream in;
    private final OutputStream out;
    private final Closeable end;
    private final String address;
    private final Object writeLock = new Object();
    private boolean closeSent;

    StreamPipe(InputStream in, OutputStream out, Closeable end, String address) {
        this.in = in;
        this.out = out;
        this.end = end;
        this.address = address;
    }

    @Override public byte[] read(int max) throws IOException {
        int len = 0;
        for (int i = 0; i < 4; i++) {
            int c = in.read();
            if (c < 0) throw new EOFException();
            len = (len << 8) | c;
        }
        if (len == 0) return null;
        // Záporná délka je i „reset relace“ z BleTransport.
        if (len < 0 || len > max) throw new IOException("délka zprávy");
        byte[] b = new byte[len];
        Wire.readFully(in, b);
        return b;
    }

    @Override public void write(byte[] msg) throws IOException {
        if (msg.length == 0) throw new IOException("prázdná zpráva");
        send(msg);
    }

    private void send(byte[] msg) throws IOException {
        int n = msg.length;
        byte[] f = new byte[4 + n];
        for (int i = 0; i < 4; i++) f[i] = (byte) (n >>> (24 - 8 * i));
        System.arraycopy(msg, 0, f, 4, n);
        synchronized (writeLock) {
            if (closeSent) throw new IOException("zavřeno");
            if (n == 0) closeSent = true;
            out.write(f, 0, f.length);
            out.flush();
        }
    }

    @Override public void close(int code) {
        try { send(new byte[0]); } catch (IOException ignored) { }
        abort();
    }

    @Override public void abort() {
        try { end.close(); } catch (IOException ignored) { }
    }

    @Override public String address() { return address; }
    @Override public Closeable key() { return end; }
    @Override public boolean ble() { return true; }
}
