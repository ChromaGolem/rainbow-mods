# bin/rails runner <rainbow-mods>/dotnet/tests/e2e/e2e_check.rb USER_ID [ask]: checks what the mod core's end-to-end
# run stored for its two mods. Exits 1 with a list of problems.
user_id, mode = ARGV
studio = Studio.find_by!(name: "Mods C# e2e studio")
a = studio.games.find_by!(name: "E2E Mod A").events.where(user_id: user_id).order(:occurred_at, :id).to_a
b = studio.games.find_by!(name: "E2E Mod B").events.where(user_id: user_id).order(:occurred_at, :id).to_a
problems = []
problems << "no events for Mod A" if a.empty?
problems << "no events for Mod B" if b.empty?
all = a + b
problems << "sdk_version: #{all.map(&:sdk_version).uniq}" unless all.all? { |e| e.sdk_version == "rainbow-bepinex 0.1.0" }
problems << "build is the mod's version: #{a.map(&:build).uniq} #{b.map(&:build).uniq}" unless a.all? { |e| e.build == "3.2.1" } && b.all? { |e| e.build == "2.0.1" }
prop = ->(e, key) { e.respond_to?(key) && !e.attributes[key.to_s].nil? ? e.public_send(key) : e.properties[key.to_s] }
problems << "host game/loader context missing" unless all.all? { |e| prop.(e, :host_game_version) == "v80" && prop.(e, :loader) == "bepinex" && prop.(e, :loader_version) == "5.4.23.2" && e.properties["host_game"] == "lethal-company" }
hashes = all.map { |e| prop.(e, :modpack_hash) }.uniq
problems << "one modpack hash on every event: #{hashes}" unless hashes.size == 1 && hashes.first.to_s.match?(/\A\h{16}\z/)

start = a.find { |e| e.category == "user" }
mods = start&.properties&.dig("mods")
if mods
  problems << "mod list on session start: #{mods.inspect}" unless mods.map { |m| m["id"] }.sort == %w[e2e.moda e2e.modb evaisa.lethallib]
else
  # Apps with the mod list feature store it themselves; it must at least have reached the collector
  problems << "no session start for Mod A" unless start
end
problems << "session ends" unless a.any? { |e| e.category == "session_end" } && b.any? { |e| e.category == "session_end" }

if mode == "ask"
  problems << "usage events were sent in ask mode before \"always\"" if a.any? { |e| e.category.in?(%w[design progression]) }
else
  design = a.find { |e| e.category == "design" && e.event_id == "config:hard_mode" }
  problems << "design event: #{design.inspect}" unless design && design.value == 1 && design.custom_01 == "co-op"
  problems << "progression event" unless a.any? { |e| e.category == "progression" && e.event_id == "Complete:moon:titan" && e.value == 3 }
end

errors_a = a.select { |e| e.category == "error" }
errors_b = b.select { |e| e.category == "error" }
own = errors_b.find { |e| e.message.to_s.include?("ModB broke") }
problems << "Mod B's exception" unless own && own.severity == "error" && own.message.include?("FakeModB.ModB.Boom")
problems << "Mod B's breadcrumbs" unless (own&.properties&.dig("breadcrumbs") || []).any? { |c| c["message"] == "Opened the shop" }
problems << "attributed_by on Mod B's error" unless own&.properties&.dig("custom_fields", "rainbow_attributed_by") == "stack"
patched = errors_a.find { |e| e.message.to_s.include?("DMD<FakeGame.World::Update>") }
problems << "the error in the game method Mod A patches" unless patched&.properties&.dig("custom_fields", "rainbow_attributed_by") == "harmony"
problems << "the game's own error was sent: #{all.select { |e| e.message.to_s.include?('game itself broke') }.size}" if all.any? { |e| e.message.to_s.include?("game itself broke") }
problems << "Mod B's error went to Mod A too" if errors_a.any? { |e| e.message.to_s.include?("ModB broke") }
path = errors_a.find { |e| e.message.to_s.include?("moda.json") }
problems << "player name in a path: #{path&.message}" unless path && path.message.include?('C:\Users\<user>\AppData') && !path.message.include?("Jane")

if problems.any?
  warn "E2E CHECK FAILED (#{mode || 'notice'})\n- " + problems.join("\n- ")
  exit 1
end
puts "E2E check passed (#{mode || 'notice'}): Mod A #{a.size} events (#{a.map(&:category).tally.map { |k, v| "#{k} #{v}" }.join(', ')}), Mod B #{b.size}"
