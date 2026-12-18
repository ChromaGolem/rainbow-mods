# bin/rails runner <rainbow-mods>/lua/tests/e2e/e2e_setup.rb: one mod per Lua loader for the end-to-end
# test (a mod is a game with a host_game; it gets a send-only rbm_ key). Prints the mod keys, in this order.
studio = Studio.find_or_create_by!(name: "Lua mods e2e studio")
keys = { "balatro" => "Better Jokers e2e", "garrys-mod" => "My Addon e2e", "cyberpunk-2077" => "Night City e2e",
         "baldurs-gate-3" => "Better Camp e2e", "hogwarts-legacy" => "Broom Tweaks e2e" }.map do |host, name|
  game = studio.games.find_or_create_by!(name: name) { |g| g.host_game = host }
  game.update!(host_game: host) unless game.host_game == host
  game.mod_key
end
puts keys.join(" ")
