# bin/rails runner <rainbow-mods>/native-uploader/tests/e2e/e2e_setup.rb: three mods (one per game the
# reporter supports) for the native crash reporter's end-to-end test. Prints their mod keys.
# Prints "skip" when this app has no mod keys yet (the server foundations for mods aren't merged).
unless Game.column_names.include?("mod_key")
  puts "skip"
  exit
end
studio = Studio.find_or_create_by!(name: "Native crash reporter e2e studio")
keys = { "skyrim" => "Frostfall Tweaks e2e", "fallout-4" => "Sanctuary Overhaul e2e", "cyberpunk-2077" => "Night City Traffic e2e" }.map do |host, name|
  game = studio.games.find_or_create_by!(name:) do |g|
    g.game_key = SecureRandom.hex(16)
    g.secret_key = SecureRandom.hex(20)
    g.host_game = host
  end
  game.mod_key
end
puts keys.join(" ")
