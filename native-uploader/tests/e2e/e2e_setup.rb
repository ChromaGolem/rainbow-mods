# bin/rails runner <rainbow-mods>/native-uploader/tests/e2e/e2e_setup.rb: mods for the native crash
# reporter's end-to-end test (Skyrim, Fallout 4, Cyberpunk 2077, and New Vegas and Starfield once the
# app knows those host games). Prints their mod keys, "-" for a host game the app doesn't have yet.
# Prints "skip" when this app has no mod keys yet (the server foundations for mods aren't merged).
unless Game.column_names.include?("mod_key")
  puts "skip"
  exit
end
studio = Studio.find_or_create_by!(name: "Native crash reporter e2e studio")
mods = {
  "skyrim" => "Frostfall Tweaks e2e", "fallout-4" => "Sanctuary Overhaul e2e", "cyberpunk-2077" => "Night City Traffic e2e",
  "fallout-new-vegas" => "Wasteland Fixes e2e", "starfield" => "Better Ship Parts e2e"
}
keys = mods.map do |host, name|
  next "-" unless ModHost.keys.include?(host)
  game = studio.games.find_or_create_by!(name:) do |g|
    g.game_key = SecureRandom.hex(16)
    g.secret_key = SecureRandom.hex(20)
    g.host_game = host
  end
  game.mod_key
end
puts keys.join(" ")
