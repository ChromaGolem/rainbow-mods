# bin/rails runner <rainbow-mods>/python/tests/e2e/e2e_setup.rb: a Sims 4 mod for the end-to-end test
# (a mod is a game with a host_game; it gets a send-only rbm_ key). Prints the mod key.
studio = Studio.find_or_create_by!(name: "Sims 4 mods e2e studio")
game = studio.games.find_or_create_by!(name: "Mood Lighting e2e") { |g| g.host_game = "the-sims-4" }
game.update!(host_game: "the-sims-4") unless game.host_game == "the-sims-4"
puts game.mod_key
