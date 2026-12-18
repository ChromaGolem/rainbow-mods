# bin/rails runner <rainbow-mods>/java/tests/e2e_setup.rb: a Minecraft mod for the Java mod core's end-to-end
# test. Prints its mod key twice (the key sent in the URL and the key the body is signed with: for a
# mod they're the same, and no secret key is involved).
studio = Studio.find_or_create_by!(name: "Java mod core e2e studio")
game = studio.games.find_or_create_by!(name: "Java mod core e2e") do |g|
  g.host_game = "minecraft"
  g.game_key = SecureRandom.hex(16)
  g.secret_key = SecureRandom.hex(20)
end
puts "#{game.mod_key} #{game.mod_key}"
