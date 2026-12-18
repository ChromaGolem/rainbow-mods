# bin/rails runner <rainbow-mods>/lua/tests/e2e/e2e_check.rb <stack> <mod key> <install id>
# Checks what one stack's run stored: a session start with the mod list, a usage event, an
# attributed error with its stack, a session end, the mod columns, and the modpack row.
stack, mod_key, user_id = ARGV
game = Game.find_by!(mod_key: mod_key)
events = Event.where(game_id: [ game.id, game.development_game&.id ].compact, user_id: user_id).order(:occurred_at, :id).to_a
fail "#{stack}: nothing stored for #{user_id}" if events.empty?
by = events.group_by(&:category)
expect = ->(ok, what) { fail "#{stack}: #{what}" unless ok }
expect.(by["user"]&.any?, "no session start")
expect.(by["design"]&.any? { |e| e.event_id == "config:hard_mode" && e.value.to_f == 1.0 }, "no config:hard_mode design event")
error = by["error"]&.first
expect.(error, "no error event")
expect.(error.message.include?("stack traceback"), "error without a stack: #{error.message[0, 200]}")
expect.(error.message.include?("<user>") || !error.message.match?(%r{/home/[a-z]}), "user name not scrubbed")
expect.(by["session_end"]&.any?, "no session end")
expect.(events.all? { |e| e.game_id == game.id }, "events went to Development data")
loaders = { "steamodded" => "steamodded", "gmod" => "gmod", "cet" => "cet", "bg3" => "bg3se", "ue4ss" => "ue4ss" }
expect.(events.all? { |e| e.loader == loaders.fetch(stack) }, "loader column: #{events.map(&:loader).uniq}")
expect.(events.all? { |e| e.host_game_version.present? }, "host_game_version missing")
expect.(events.all? { |e| e.modpack_hash.present? }, "modpack_hash missing")
expect.(events.all? { |e| e.sdk_version == "rainbow-#{stack} 0.2.0" }, "sdk_version: #{events.map(&:sdk_version).uniq}")
expect.(events.all? { |e| e.properties["mod_id"].present? && e.properties["host_game"] == game.host_game }, "mod_id/host_game properties: #{error.properties.slice('mod_id', 'host_game')}")
pack = game.modpacks.find_by(modpack_hash: events.first.modpack_hash)
expect.(pack && pack.mods_count >= 2, "modpack row missing")
puts "E2E #{stack} OK: #{events.size} events (#{by.keys.sort.join(', ')}), modpack #{pack.modpack_hash} with #{pack.mods_count} mods"
