package gg.rainbowanalytics.mods.fabric;

import gg.rainbowanalytics.mods.Prompt;
import gg.rainbowanalytics.mods.internal.Core;
import net.fabricmc.fabric.api.client.screen.v1.ScreenEvents;
import net.minecraft.client.Minecraft;
import net.minecraft.client.gui.screens.ConfirmScreen;
import net.minecraft.client.gui.screens.Screen;
import net.minecraft.client.gui.screens.TitleScreen;
import net.minecraft.network.chat.Component;

import java.util.Optional;

/** When the title screen opens, shows the core's next prompt as a vanilla two-button screen, then returns. */
final class TitleScreenPrompt {
    private TitleScreenPrompt() {}

    static void register() {
        ScreenEvents.AFTER_INIT.register((client, screen, width, height) -> {
            if (!(screen instanceof TitleScreen)) return;
            rememberPlayerName(client);
            Core core = Core.instance();
            if (core == null) return;
            Optional<Prompt> prompt = core.nextPrompt();
            if (prompt.isEmpty()) return;
            client.execute(() -> show(client, screen, prompt.get()));
        });
    }

    private static void show(Minecraft client, Screen back, Prompt prompt) {
        client.gui.setScreen(new ConfirmScreen(yes -> {
            prompt.answer().accept(yes);
            client.gui.setScreen(back);
        }, Component.literal(prompt.title()), Component.literal(prompt.message()),
                Component.literal(prompt.yes()), Component.literal(prompt.no())));
    }

    /** The signed-in name is scrubbed out of anything sent, in case a mod puts it in an error message. */
    private static void rememberPlayerName(Minecraft client) {
        try {
            String name = client.getUser().getName();
            if (name != null && !FabricPlatform.PRIVATE_WORDS.contains(name)) FabricPlatform.PRIVATE_WORDS.add(name);
        } catch (Throwable ignored) {
            // Paths are scrubbed regardless
        }
    }
}
