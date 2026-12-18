# bin/rails runner <rainbow-mods>/dotnet/tmodloader/tests/e2e/e2e_check.rb: checks what the two test mods sent
# from a real tModLoader server. Exits 1 with a list of problems.
studio = Studio.find_by!(name: "tModLoader e2e studio")
call = studio.games.find_by!(name: "Rainbow E2E (Call)")
direct = studio.games.find_by!(name: "Rainbow E2E (direct)")
problems = []

{ call => [ "rainbowe2e", "1.2.3" ], direct => [ "rainbowe2edirect", "2.0.0" ] }.each do |game, (mod_id, version)|
  events = game.events.order(:occurred_at, :id).to_a
  if events.empty?
    problems << "#{game.name}: no events (development data has #{game.development_game&.events&.count.to_i})"
    next
  end
  problems << "#{game.name}: sdk_version #{events.map(&:sdk_version).uniq}" unless events.all? { |e| e.sdk_version.to_s.start_with?("rainbow-tmodloader ") }
  problems << "#{game.name}: loader #{events.map(&:loader).uniq}" unless events.all? { |e| e.loader == "tmodloader" && e.loader_version.to_s.match?(/\A20\d\d\.\d+/) }
  problems << "#{game.name}: host_game_version #{events.map(&:host_game_version).uniq}" unless events.all? { |e| e.host_game_version.to_s.start_with?("1.4.4") }
  problems << "#{game.name}: build #{events.map(&:build).uniq}" unless events.all? { |e| e.build == version }
  problems << "#{game.name}: no modpack_hash" unless events.all? { |e| e.modpack_hash.to_s.match?(/\A\h{16}\z/) }
  start = events.find { |e| e.category == "user" }
  problems << "#{game.name}: no session start" unless start
  pack = Modpack.find_by(game: game, modpack_hash: start&.modpack_hash)
  ids = (pack&.mods || []).map { |m| m["id"].to_s.downcase }
  problems << "#{game.name}: mod list #{ids.inspect}" unless (%w[modloader rainbowanalytics rainbowe2e rainbowe2edirect] - ids).empty?
  problems << "#{game.name}: the unrelated error was sent" if events.any? { |e| e.message.to_s.include?("e2e unrelated") }
  problems << "#{game.name}: got the other mod's error" if events.any? { |e| e.message.to_s.include?(game == call ? "e2e direct mod exception" : "e2e call mod exception") }
end

call_events = call.events.to_a
problems << "Call: design event" unless call_events.any? { |e| e.category == "design" && e.event_id == "e2e:call:loaded" && e.value == 3 }
problems << "Call: progression event" unless call_events.any? { |e| e.category == "progression" && e.event_id.to_s.include?("bosses:eye_of_cthulhu") }
error = call_events.find { |e| e.category == "error" && e.message.to_s.include?("e2e call mod exception") }
problems << "Call: the logged exception (Logger.Error) wasn't reported" unless error
problems << "Call: its stack is missing" unless error&.message.to_s.include?("RainbowE2E.Explode")
crumbs = (error&.properties&.dig("breadcrumbs") || []).map { |c| c["message"] }
problems << "Call: breadcrumbs #{crumbs.inspect}" unless crumbs.include?("Loaded the Call e2e mod")

direct_events = direct.events.to_a
problems << "Direct: design event" unless direct_events.any? { |e| e.category == "design" && e.event_id == "e2e:direct:loaded" }
problems << "Direct: dimension" unless direct_events.select { |e| e.category == "design" }.all? { |e| e.custom_01 == "server" }
foreign = direct_events.find { |e| e.category == "error" && e.message.to_s.include?("e2e direct mod exception") }
problems << "Direct: an error logged by another logger with this mod's code in the stack wasn't attributed" unless foreign
problems << "Direct: its stack is missing" unless foreign&.message.to_s.include?("Deep.Explode")

if problems.any?
  warn "E2E CHECK FAILED\n- " + problems.join("\n- ")
  exit 1
end
puts "E2E check passed: Call mod #{call_events.size} events (#{call_events.map(&:category).tally}), direct mod #{direct_events.size} (#{direct_events.map(&:category).tally})"
