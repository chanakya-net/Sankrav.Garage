# The PR is public. Never include attribute values, resource IDs, instance keys or diagnostics.
[.resource_changes[] | select(.mode == "managed" and .change.actions != ["no-op"]) |
  {type, name, actions: .change.actions}]
| if length == 0 then "No managed resource changes."
  else group_by([.type, .name, .actions])[] |
    "\(length) × \(.[0].type).\(.[0].name) (\(.[0].actions | join(", ")))"
  end
