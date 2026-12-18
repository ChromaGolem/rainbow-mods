package gg.rainbowanalytics.mods.neoforge;

import gg.rainbowanalytics.mods.Prompt;
import gg.rainbowanalytics.mods.internal.Core;
import net.minecraft.client.Minecraft;
import net.minecraft.client.gui.screens.ConfirmScreen;
import net.minecraft.client.gui.screens.Screen;
import net.minecraft.client.gui.screens.TitleScreen;
import net.minecraft.network.chat.Component;
import net.neoforged.neoforge.client.event.ScreenEvent;
import net.neoforged.neoforge.common.NeoForge;

import java.util.Optional;

/** Client only: shows the one-time notice (or the question, in ask mode) when the title screen opens. */
final class ClientPrompt {
    private ClientPrompt() {}

    static void register() {
        NeoForge.EVENT_BUS.addListener(ScreenEvent.Init.Post.class, event -> {
            Screen screen = event.getScreen();
            if (!(screen instanceof TitleScreen)) return;
            Minecraft client = Minecraft.getInstance();
            rememberPlayerName(client);
            Core core = Core.instance();
            if (core == null) return;
            Optional<Prompt> prompt = core.nextPrompt();
            if (prompt.isEmpty()) return;
            client.execute(() -> show(client, screen, prompt.get()));
        });
    }

    private static void show(Minecraft client, Screen back, Prompt prompt) {
        client.setScreen(new ConfirmScreen(yes -> {
            prompt.answer().accept(yes);
            client.setScreen(back);
        }, Component.literal(prompt.title()), Component.literal(prompt.message()),
                Component.literal(prompt.yes()), Component.literal(prompt.no())));
    }

    private static void rememberPlayerName(Minecraft client) {
        try {
            String name = client.getUser().getName();
            if (name != null && !NeoForgePlatform.PRIVATE_WORDS.contains(name)) NeoForgePlatform.PRIVATE_WORDS.add(name);
        } catch (Throwable ignored) {
            // Paths are scrubbed regardless
        }
    }
}
