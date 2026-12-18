package gg.rainbowanalytics.mods.internal;

import java.io.ByteArrayOutputStream;
import java.io.IOException;
import java.io.InputStream;
import java.io.OutputStream;
import java.net.HttpURLConnection;
import java.net.URI;
import java.nio.charset.StandardCharsets;
import java.util.Base64;
import java.util.List;
import java.util.regex.Matcher;
import java.util.regex.Pattern;
import java.util.zip.GZIPOutputStream;
import javax.crypto.Mac;
import javax.crypto.spec.SecretKeySpec;

/** Posts one batch of events to the collector: POST {host}/v2/{mod key}/events, gzipped and signed. */
public final class Sender {
    public enum Outcome { DELIVERED, RATE_LIMITED, BAD_KEY, TOO_LARGE, FAILED }

    public record Result(Outcome outcome, long retryAfterSeconds) {}

    private static final Pattern RETRY_AFTER = Pattern.compile("\"retry_after\"\\s*:\\s*(\\d+)");
    private static final int TIMEOUT_MS = 10_000;

    private final String host;

    public Sender(String host) {
        this.host = host.endsWith("/") ? host.substring(0, host.length() - 1) : host;
    }

    public Result send(String key, String signingKey, List<String> eventLines) {
        HttpURLConnection http = null;
        try {
            byte[] body = ("[" + String.join(",", eventLines) + "]").getBytes(StandardCharsets.UTF_8);
            boolean gzip = body.length > 1024;
            if (gzip) body = gzip(body);
            http = (HttpURLConnection) URI.create(host + "/v2/" + key + "/events").toURL().openConnection();
            http.setRequestMethod("POST");
            http.setConnectTimeout(TIMEOUT_MS);
            http.setReadTimeout(TIMEOUT_MS);
            http.setDoOutput(true);
            http.setUseCaches(false);
            http.setRequestProperty("Content-Type", "application/json");
            if (gzip) http.setRequestProperty("Content-Encoding", "gzip");
            http.setRequestProperty("Authorization", sign(body, signingKey));
            http.setFixedLengthStreamingMode(body.length);
            try (OutputStream out = http.getOutputStream()) {
                out.write(body);
            }
            int status = http.getResponseCode();
            String text = read(status >= 400 ? http.getErrorStream() : http.getInputStream());
            if (status == 401 || status == 403 || status == 404) return new Result(Outcome.BAD_KEY, 0);
            if (status == 413) return new Result(Outcome.TOO_LARGE, 0);
            // 400 lists events the server refused; the rest were kept, so the batch counts as delivered (GA's rule)
            if (status == 200 || status == 201 || status == 202 || status == 204 || status == 400) {
                long retry = retryAfter(http.getHeaderField("Retry-After"), text);
                return retry > 0 ? new Result(Outcome.RATE_LIMITED, retry) : new Result(Outcome.DELIVERED, 0);
            }
            if (status == 429) return new Result(Outcome.RATE_LIMITED, Math.max(60, retryAfter(http.getHeaderField("Retry-After"), text)));
            return new Result(Outcome.FAILED, 0);
        } catch (IOException | RuntimeException e) {
            return new Result(Outcome.FAILED, 0);
        } finally {
            if (http != null) http.disconnect();
        }
    }

    static long retryAfter(String header, String body) {
        if (header != null) {
            try {
                return Math.max(0, Long.parseLong(header.strip()));
            } catch (NumberFormatException ignored) {
                // An HTTP date: fall through to the body
            }
        }
        if (body != null && body.contains("\"rate_limited\"")) {
            Matcher m = RETRY_AFTER.matcher(body);
            return m.find() ? Long.parseLong(m.group(1)) : 60;
        }
        return 0;
    }

    /** base64(HMAC-SHA256(body, key)), the collector's Authorization header. */
    public static String sign(byte[] body, String key) {
        try {
            Mac mac = Mac.getInstance("HmacSHA256");
            mac.init(new SecretKeySpec(key.getBytes(StandardCharsets.UTF_8), "HmacSHA256"));
            return Base64.getEncoder().encodeToString(mac.doFinal(body));
        } catch (Exception e) {
            throw new IllegalStateException(e);
        }
    }

    private static byte[] gzip(byte[] body) throws IOException {
        ByteArrayOutputStream out = new ByteArrayOutputStream(body.length / 4 + 64);
        try (GZIPOutputStream gz = new GZIPOutputStream(out)) {
            gz.write(body);
        }
        return out.toByteArray();
    }

    private static String read(InputStream in) throws IOException {
        if (in == null) return "";
        try (InputStream stream = in) {
            return new String(stream.readNBytes(64 * 1024), StandardCharsets.UTF_8);
        }
    }
}
