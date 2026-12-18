package gg.rainbowanalytics.mods.hytale;

final class Reflect {
    private Reflect() {}

    /** Calls a public no-argument method, or returns null if there's no such method. */
    static Object call(Object target, String method) {
        if (target == null) return null;
        try {
            return target.getClass().getMethod(method).invoke(target);
        } catch (ReflectiveOperationException | RuntimeException e) {
            return null;
        }
    }
}
