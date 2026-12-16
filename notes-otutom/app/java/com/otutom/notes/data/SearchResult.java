package com.otutom.notes.data;

import java.util.List;

public final class SearchResult {
    public final Message message;
    public final String groupName;
    public final List<String> tags;

    public SearchResult(Message message, String groupName, List<String> tags) {
        this.message = message;
        this.groupName = groupName;
        this.tags = tags;
    }
}
