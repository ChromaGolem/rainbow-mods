package com.hypixel.hytale.server.core.plugin;

import java.nio.file.Path;

/** Compile-only stub of the Hytale server class of the same name (only what the adapter calls). */
public abstract class JavaPlugin extends PluginBase {
    public JavaPlugin(JavaPluginInit init) { }

    protected void setup() { }

    protected void start() { }

    protected void shutdown() { }

    public Path getFile() { throw new UnsupportedOperationException("stub"); }
}
