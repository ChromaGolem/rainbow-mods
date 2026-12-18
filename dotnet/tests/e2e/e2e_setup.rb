# bin/rails runner <rainbow-mods>/dotnet/tests/e2e/e2e_setup.rb: two games standing in for two mods, for the C# mod
# core's end-to-end test. Prints "key_a secret_a key_b secret_b". When the app has send-only mod keys
# (Game#mod_key), it prints those with "-" for the secrets, so the test sends the way shipped mods do.
studio = Studio.find_or_create_by!(name: "Mods C# e2e studio") { |s| s.plan = "studio" }
games = %w[E2E\ Mod\ A E2E\ Mod\ B].map do |name|
  studio.games.find_or_create_by!(name: name) do |g|
    g.game_key = SecureRandom.hex(16)
    g.secret_key = SecureRandom.hex(20)
  end
end
mod_keys = games.first.respond_to?(:mod_key) && games.all? { |g| g.mod_key.present? }
puts games.flat_map { |g| mod_keys ? [ g.mod_key, "-" ] : [ g.game_key, g.secret_key ] }.join(" ")
