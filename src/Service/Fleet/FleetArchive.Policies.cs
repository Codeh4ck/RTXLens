using System.Text.Json;
using RTXLens.Contracts.Fleet;

namespace RTXLens.Service.Fleet;

internal sealed partial class FleetArchive
{
    private readonly List<FleetPolicy> _policies = [];
    public FleetPolicy[] Policies => [.. _policies];

    public FleetPolicy SavePolicy(FleetPolicy policy)
    {
        using (_storageLock.EnterScope())
        {
            policy.Validate();

            policy = policy with
            {
                Name = policy.Name.Trim(),
                Settings = [.. policy.Settings.OrderBy(s => s.Key)]
            };

            var index = _policies.FindIndex(p => p.Id == policy.Id);
            if (index < 0 && policy.Id != Guid.Empty)
            {
                throw new ArgumentException("This policy no longer exists.");
            }

            if (_policies.Any(p => p.Id != policy.Id && p.Name.Equals(policy.Name, StringComparison.OrdinalIgnoreCase)))
            {
                throw new ArgumentException("Choose a unique policy name.");
            }

            if (policy.GroupId is { } group && _groups.All(g => g.Id != group))
            {
                throw new ArgumentException("Choose an existing group.");
            }

            if (index < 0)
            {
                policy = policy with { Id = Guid.NewGuid() };
            }
            else if (_policies[index] with { Settings = policy.Settings } == policy && _policies[index].Settings.SequenceEqual(policy.Settings))
            {
                return _policies[index];
            }

            _database.Execute("""
                              INSERT INTO policies(id,body) VALUES(?,?)
                              ON CONFLICT(id) DO UPDATE SET body=excluded.body
                              """,
                Key(policy.Id), JsonSerializer.Serialize(policy, Json.FleetPolicy));

            if (index < 0)
            {
                _policies.Add(policy);
            }
            else
            {
                _policies[index] = policy;
            }

            return policy;
        }
    }

    public void DeletePolicy(Guid id)
    {
        using (_storageLock.EnterScope())
        {
            _database.Execute("DELETE FROM policies WHERE id=?", Key(id));
            _policies.RemoveAll(p => p.Id == id);
        }
    }
}
