package com.otutom.notes.cast;

import java.io.Closeable;
import java.io.IOException;

/** Spojení dvou uzlů po celých zprávách: WebSocket v síti, nebo StreamPipe nad BLE. */
interface Pipe {
    /** Další zpráva, nebo null po řádném zavření. */
    byte[] read(int max) throws IOException;
    void write(byte[] msg) throws IOException;
    /** Řádně zavře; jen z vlákna, které smí čekat. Přes BLE se důvod nepřenáší. */
    void close(int code);
    /** Ukončí spojení hned; neblokuje. */
    void abort();
    /** Adresa pro omezení pokusů. */
    String address();
    /** Pod čím uzel spojení eviduje. */
    Closeable key();
    boolean ble();
}
