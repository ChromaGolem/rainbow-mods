# bin/rails runner <rainbow-mods>/dotnet/bannerlord/tests/e2e/e2e_check.rb GAME USER_ID STACK HOST_GAME VERSION EXPECT...:
# checks what one end-to-end run stored. EXPECT: "error:<severity>:<text>" (an error containing text with
# that severity, attributed to this mod), "noerror:<text>" (no error containing text), "crumb:<text>".
game_name, user_id, stack, host_game, game_version, *expect = ARGV
studio = Studio.find_by!(name: "Mods adapters e2e studio")
events = studio.games.find_by!(name: game_name).events.where(user_id: user_id).order(:occurred_at, :id).to_a
prop = ->(e, key) { e.respond_to?(key) && !e.attributes[key.to_s].nil? ? e.public_send(key) : e.properties[key.to_s] }
problems = []
problems << "no events for #{game_name} / #{user_id}" if events.empty?
problems << "sdk_version: #{events.map(&:sdk_version).uniq}" unless events.all? { |e| e.sdk_version == "#{stack} 0.1.0" }
problems << "host game context: #{events.map { |e| [ e.properties['host_game'], prop.(e, :host_game_version) ] }.uniq}" unless events.all? { |e| e.properties["host_game"] == host_game && prop.(e, :host_game_version) == game_version }
problems << "no session start" unless events.any? { |e| e.category == "user" }
errors = events.select { |e| e.category == "error" }
expect.each do |rule|
  kind, *rest = rule.split(":")
  case kind
  when "error"
    severity, text = rest[0], rest[1..].join(":")
    found = errors.find { |e| e.message.to_s.include?(text) }
    problems << "an error with #{text.inspect}: #{errors.map { |e| e.message.to_s[0, 80] }}" unless found
    problems << "severity of #{text.inspect}: #{found.severity}" if found && found.severity != severity
  when "noerror"
    text = rest.join(":")
    problems << "an error that isn't this mod's was sent: #{text}" if errors.any? { |e| e.message.to_s.include?(text) }
  when "crumb"
    text = rest.join(":")
    problems << "breadcrumb #{text.inspect}" unless errors.any? { |e| (e.properties.dig("breadcrumbs") || []).any? { |c| c["message"] == text } }
  end
end
if problems.any?
  warn "E2E CHECK FAILED (#{stack})\n- " + problems.join("\n- ")
  exit 1
end
puts "E2E check passed (#{stack}): #{events.size} events (#{events.map(&:category).tally.map { |k, v| "#{k} #{v}" }.join(', ')})"
