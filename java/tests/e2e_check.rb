# bin/rails runner <rainbow-mods>/java/tests/e2e_check.rb MODE USER_ID: checks what the Java mod core's
# end-to-end run stored (MODE full or dev). Exits 1 with a list of problems.
mode, user_id = ARGV
game = Game.find_by!(name: "Java mod core e2e")
problems = []
field = ->(e, key) { e[key] }

if mode == "dev"
  dev = game.development_game
  events = dev ? dev.events.where(user_id: user_id).to_a : []
  problems << "a dev run's events didn't reach Development data" unless events.any? { |e| e.category == "design" && e.event_id == "e2e:dev" }
  problems << "a dev run's events reached the real reports" if game.events.where(user_id: user_id).exists?
else
  events = game.events.where(user_id: user_id).order(:occurred_at, :id).to_a
  by = ->(category, event_id = nil) { events.select { |e| e.category == category && (event_id.nil? || e.event_id == event_id) } }

  problems << "no events for #{user_id}" if events.empty?
  problems << "sdk versions: #{events.map(&:sdk_version).uniq}" unless events.all? { |e| e.sdk_version.to_s.start_with?("rainbow-fabric ") }
  problems << "builds: #{events.map(&:build).uniq}" unless events.all? { |e| e.build == "1.2.0" }
  %w[host_game_version loader loader_version modpack_hash].each do |key|
    problems << "#{key}: #{events.map { |e| field.(e, key) }.uniq}" unless events.all? { |e| field.(e, key).present? }
  end
  problems << "host_game/mod_id: #{events.first&.properties&.slice('host_game', 'mod_id')}" unless events.all? { |e| e.properties["host_game"] == "minecraft" && e.properties["mod_id"] == "examplemod" }
  start = by.("user").first
  mods = start && (start.properties["mods"] || [])
  modpack = Modpack.find_by(game_id: game.id, modpack_hash: start&.modpack_hash) if defined?(Modpack) && start
  listed = modpack&.try(:mods) || mods
  problems << "session start mods list: #{listed.inspect}" unless listed.is_a?(Array) && listed.any? { |m| m["id"] == "sodium" && m["version"] == "0.8.0" }
  problems << "no session end" if by.("session_end").empty?
  design = by.("design", "config:hard_mode").first
  problems << "design event: #{design&.attributes.inspect}" unless design && design.value == 1 && design.custom_01 == "hardcore"
  found = by.("event", "structure_found").first
  problems << "named event: #{found&.properties.inspect}" unless found && found.properties["custom_fields"] == { "type" => "ancient_city", "depth" => -52, "with_elytra" => true }
  problems << "progression event" unless by.("progression", "Complete:chapter1:the_nether").first&.value == 300
  reported = by.("error").find { |e| e.message.to_s.start_with?("e2e reported error") }
  if reported.nil?
    problems << "reported error missing"
  else
    problems << "player name not scrubbed: #{reported.message}" if reported.message.include?("SteveE2E")
    crumbs = Array(reported.properties["breadcrumbs"]).map { |c| c["message"] }
    problems << "breadcrumbs: #{crumbs}" unless crumbs.include?("Loaded 12 custom structures")
  end
  uncaught = by.("error").find { |e| e.message.to_s.include?("e2e uncaught from examplemod") }
  problems << "uncaught error from the mod's code: #{uncaught&.attributes.inspect}" unless uncaught && uncaught.severity == "critical" && uncaught.message.include?("com.example.mod.ExampleMod.onTick") && uncaught.properties["thread"] == "Worker-Main-3"
  problems << "an error with no registered mod in its stack was sent" if events.any? { |e| e.message.to_s.include?("must stay local") }
  crash = by.("error").find { |e| e.properties["error_source"] == "crash_report" }
  problems << "crash report from the last run: #{crash&.attributes.inspect}" unless crash && crash.properties["crash_description"] == "Ticking entity" && crash.message.include?("FollowGoal.tick")
  problems << "crash report leaked report details" if crash && crash.message.include?("Rex")
end

if problems.any?
  warn "E2E CHECK FAILED (#{mode})\n- " + problems.join("\n- ")
  exit 1
end
puts "E2E check passed (#{mode}): #{events.size} events (#{events.map(&:category).tally.map { |k, v| "#{k} #{v}" }.join(', ')})"
