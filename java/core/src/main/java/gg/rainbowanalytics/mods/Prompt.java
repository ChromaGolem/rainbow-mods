package gg.rainbowanalytics.mods;

import java.util.function.Consumer;

/**
 * A question or notice for the player, which a client adapter shows as a two-button screen (on the
 * title screen, never mid-game). The core decides the words; the adapter only draws them.
 *
 * @param answer called with true for {@code yes}, false for {@code no}; safe to call from any thread
 */
public record Prompt(String title, String message, String yes, String no, Consumer<Boolean> answer) {}
