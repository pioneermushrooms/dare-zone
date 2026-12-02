-- Last team standing pays double
-- Tells everyone how many teams are left each time a team is knocked out (spectators are not counted).
-- When a round is won, the winning team gets a bonus on top of the usual points. Needs the arena's lives rule.
-- Change: BONUS = the flag points paid to the winning team.

local BONUS = 200
local SPECTATOR = 8   -- the ship number of a pilot who is only watching

local names = {[0] = 'Red', [1] = 'Blue', [2] = 'Green', [3] = 'Yellow'}

local function team_name(t)
  return names[t] or ('Team ' .. t)
end

-- how many teams have a pilot in a ship, not counting the team that just went out
local function teams_left(gone)
  local seen, n = {}, 0
  for _, p in ipairs(players()) do
    if p.ship ~= SPECTATOR and p.team ~= gone and not seen[p.team] then
      seen[p.team] = true
      n = n + 1
    end
  end
  return n
end

on('team.out', function(e)
  local n = teams_left(e.team)
  announce(team_name(e.team) .. ' is out! ' .. n .. (n == 1 and ' team left' or ' teams left'))
end)

on('round.won', function(e)
  if not e.team then return end
  pay(e.team, BONUS)
  announce(team_name(e.team) .. ' wins the round: +' .. BONUS .. ' bonus points')
end)
