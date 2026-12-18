# bin/rails runner <rainbow-mods>/python/tests/e2e/e2e_check.rb <mod key> <install id>
# Checks what the Sims 4 run stored: a session start with the mod list, a usage event, an
# attributed error with its traceback (user name scrubbed), a session end, the mod columns, and
# the modpack row.
mod_key, user_id = ARGV
game = Game.find_by!(mod_key: mod_key)
events = Event.where(game_id: [ game.id, game.development_game&.id ].compact, user_id: user_id).order(:occurred_at, :id).to_a
fail "nothing stored for #{user_id}" if events.empty?
by = events.group_by(&:category)
expect = ->(ok, what) { fail "sims4: #{what}" unless ok }
expect.(by["user"]&.any?, "no session start")
expect.(by["design"]&.any? { |e| e.event_id == "config:hard_mode" && e.value.to_f == 1.0 }, "no config:hard_mode design event")
error = by["error"]&.first
expect.(error, "no error event")
expect.(error.message.include?("Traceback (most recent call last)") && error.message.include?("recolor"), "error without its traceback: #{error.message[0, 300]}")
expect.(error.message.include?("KeyError: 'glow_color'"), "error message: #{error.message[0, 300]}")
expect.(!error.message.include?("Jane"), "user name not scrubbed: #{error.message[0, 300]}")
expect.(by["session_end"]&.any?, "no session end")
expect.(events.all? { |e| e.game_id == game.id }, "events went to Development data")
expect.(events.all? { |e| e.loader == "ts4script" }, "loader column: #{events.map(&:loader).uniq}")
expect.(events.all? { |e| e.host_game_version == "1.111.102.1030" }, "host_game_version: #{events.map(&:host_game_version).uniq}")
expect.(events.all? { |e| e.modpack_hash.present? }, "modpack_hash missing")
expect.(events.all? { |e| e.sdk_version == "rainbow-sims4 0.1.0" }, "sdk_version: #{events.map(&:sdk_version).uniq}")
expect.(events.all? { |e| e.properties["mod_id"] == "mood_lighting" && e.properties["host_game"] == "the-sims-4" }, "mod_id/host_game properties: #{error.properties.slice('mod_id', 'host_game')}")
pack = game.modpacks.find_by(modpack_hash: events.first.modpack_hash)
expect.(pack && pack.mods_count >= 3, "modpack row missing or short")
puts "E2E sims4 OK: #{events.size} events (#{by.keys.sort.join(', ')}), modpack #{pack.modpack_hash} with #{pack.mods_count} mods"
