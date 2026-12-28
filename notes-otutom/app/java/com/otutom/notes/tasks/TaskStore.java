package com.otutom.notes.tasks;

import com.otutom.notes.core.Lang;
import android.content.Context;

import java.io.IOException;
import java.text.Collator;
import java.util.ArrayList;
import java.util.List;
import java.util.Locale;
import java.util.Map;

import com.otutom.notes.App;
import com.otutom.notes.IdentityStore;
import com.otutom.notes.core.Crypto;
import com.otutom.notes.core.Json;
import com.otutom.notes.core.Protocol;
import com.otutom.notes.data.Db;
import com.otutom.notes.data.Member;
import com.otutom.notes.service.TaskReminders;

/** Projekty a úkoly v úložišti doplňků: projekt = prostor, sdílí se a synchronizuje stejně jako data doplňku. */
public final class TaskStore {
    public static final class Project {
        public final String space, name;
        Project(String space, String name) { this.space = space; this.name = name; }
    }

    private final App app;

    public TaskStore(Context c) { app = App.get(c); }

    public List<Project> projects() {
        List<Project> out = new ArrayList<>();
        String self = IdentityStore.get(app).id;
        for (String space : app.db.getPluginSpaces(Task.PLUGIN)) {
            Project p = project(space);
            if (p == null) continue;
            if (app.db.getGroup(space) != null) {
                Member me = app.db.getMember(space, self);
                if (me == null || me.status != Protocol.MEMBER_JOINED) continue;
            }
            out.add(p);
        }
        Collator cz = Collator.getInstance(new Locale("cs"));
        out.sort((a, b) -> cz.compare(a.name, b.name));
        return out;
    }

    public Project project(String space) {
        Db.PluginRow r = app.db.getPluginRecord(space, Task.PLUGIN, Task.PROJECTS + "/" + Task.PROJECT_KEY);
        if (r == null || r.record.deleted) return null;
        try {
            Object o = Json.parse(r.record.json), n = o instanceof Map ? ((Map<?, ?>) o).get("nazev") : null;
            return new Project(space, n instanceof String && !((String) n).isEmpty() ? (String) n : Lang.t("Projekt"));
        } catch (IOException e) {
            return new Project(space, Lang.t("Projekt"));
        }
    }

    public String create(String name) {
        String space = newId();
        rename(space, name);
        return space;
    }

    public void rename(String space, String name) {
        app.engine.savePluginRecord(space, Task.PLUGIN, Task.PROJECTS, Task.PROJECT_KEY, "{\"nazev\":" + Json.quote(name) + "}", false);
        if (app.db.getGroup(space) != null) app.engine.renameGroup(space, name);
    }

    public static String newId() { return Crypto.hex(Crypto.random(16)); }

    public TaskTree tree(String space) { return new TaskTree(tasks(space)); }

    public List<Task> tasks(String space) {
        List<Task> out = new ArrayList<>();
        for (Db.PluginRow r : app.db.getPluginCollection(space, Task.PLUGIN, Task.TASKS)) {
            Task t = Task.read(r.record.key, r.record.json);
            if (t != null) out.add(t);
        }
        return out;
    }

    public Task task(String space, String id) {
        Db.PluginRow r = app.db.getPluginRecord(space, Task.PLUGIN, Task.TASKS + "/" + id);
        return r == null || r.record.deleted ? null : Task.read(id, r.record.json);
    }

    public void save(String space, List<Task> tasks) {
        TaskReminders.beforeEdit(app);
        for (Task t : tasks) app.engine.savePluginRecord(space, Task.PLUGIN, Task.TASKS, t.id, t.toJson(), false);
        TaskReminders.edited(app);
    }

    public void delete(String space, List<Task> tasks) {
        TaskReminders.beforeEdit(app);
        for (Task t : tasks) app.engine.savePluginRecord(space, Task.PLUGIN, Task.TASKS, t.id, null, true);
        TaskReminders.edited(app);
    }
}
