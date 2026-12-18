# bin/rails runner <rainbow-mods>/dotnet/tmodloader/tests/e2e/e2e_setup.rb: two Terraria mods for the tModLoader
# end-to-end test, one per test mod. Prints their mod keys: CALL_KEY DIRECT_KEY
studio = Studio.find_or_create_by!(name: "tModLoader e2e studio") { |s| s.plan = "studio" }
keys = [ "Rainbow E2E (Call)", "Rainbow E2E (direct)" ].map do |name|
  studio.games.find_or_create_by!(name: name) do |g|
    g.host_game = "terraria"
    g.game_key = SecureRandom.hex(16)
    g.secret_key = SecureRandom.hex(20)
  end.mod_key
end
puts keys.join(" ")
