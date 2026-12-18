# bin/rails runner <rainbow-mods>/native-uploader/tests/e2e/e2e_check.rb: checks what the end-to-end run
# stored. Exits 1 with a list of problems.
studio = Studio.find_by!(name: "Native crash reporter e2e studio")
problems = []
expect = {
  "Frostfall Tweaks e2e" => { host_version: "1.6.1170", loader: "skse", build: "2.1.0", message: "Crash: EXCEPTION_ACCESS_VIOLATION in FrostfallTweaks.dll+0013C4D", game: "skyrimse" },
  "Sanctuary Overhaul e2e" => { host_version: "1.10.984", loader: "f4se", build: "0.4", message: "Crash: EXCEPTION_ACCESS_VIOLATION at Fallout4.exe+27BBA80\nwith Sanctuary Overhaul.esp records in use", game: "fallout4" },
  "Night City Traffic e2e" => { host_version: "3.0.79.11220", loader: "red4ext", build: "0.9.2", message: "Crash: EXCEPTION_ACCESS_VIOLATION in NightCityTraffic.dll+0011234", game: "cyberpunk2077" },
  # Only when the app knows these host games (e2e_setup.rb skips them otherwise)
  "Wasteland Fixes e2e" => { host_version: "1.4.0.525", loader: "nvse", build: "1.3.0", message: "Crash: EXCEPTION_ACCESS_VIOLATION in WastelandFixes.dll+0012A40", game: "falloutnv", optional: true },
  "Better Ship Parts e2e" => { host_version: "1.15.222", loader: "sfse", build: "0.6.1", message: "Crash: EXCEPTION_ACCESS_VIOLATION in BetterShipParts.dll+0011A20", game: "starfield", optional: true }
}
expect.each do |name, want|
  game = studio.games.find_by(name:)
  next if game.nil? && want[:optional]
  game or (problems << "#{name}: missing" and next)
  errors = game.events.where(category: "error").to_a
  test_crash = game.development_game&.events&.where(category: "error")&.to_a || []
  problems << "#{name}: expected 1 crash, got #{errors.size}" unless errors.size == 1
  e = errors.first or next
  problems << "#{name}: not stored as a crash (#{e.properties["crash"].inspect})" unless e.properties["crash"].is_a?(Hash) && e.severity == "critical"
  problems << "#{name}: message #{e.message.inspect}" unless e.message.start_with?(want[:message])
  problems << "#{name}: host game version #{e.host_game_version.inspect}" unless e.host_game_version == want[:host_version]
  problems << "#{name}: loader #{e.loader.inspect}" unless e.loader == want[:loader]
  problems << "#{name}: build #{e.build.inspect}" unless e.build == want[:build]
  problems << "#{name}: sdk #{e.sdk_version}" unless e.sdk_version.start_with?("rainbow-native-uploader ")
  problems << "#{name}: edition #{e.properties.dig("custom_fields", "game").inspect}" unless e.properties.dig("custom_fields", "game") == want[:game]
  problems << "#{name}: no modpack" unless e.modpack_hash.present? && game.modpacks.where(modpack_hash: e.modpack_hash).exists?
  problems << "#{name}: test crash didn't reach Development data" if name == "Frostfall Tweaks e2e" && test_crash.none? { |t| t.message.start_with?("Crash: TEST_CRASH") }
end
if problems.any?
  puts problems
  exit 1
end
puts "Native crash reporter e2e: all checks passed"
