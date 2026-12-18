# bin/rails runner <rainbow-mods>/dotnet/bannerlord/tests/e2e/e2e_setup.rb NAME: a game standing in for one mod,
# for the Bannerlord and KSP end-to-end tests. Prints "key secret" ("mod_key -" when the app has send-only mod keys).
studio = Studio.find_or_create_by!(name: "Mods adapters e2e studio") { |s| s.plan = "studio" }
game = studio.games.find_or_create_by!(name: ARGV.first || "E2E Mod") do |g|
  g.game_key = SecureRandom.hex(16)
  g.secret_key = SecureRandom.hex(20)
end
puts(game.respond_to?(:mod_key) && game.mod_key.present? ? "#{game.mod_key} -" : "#{game.game_key} #{game.secret_key}")
