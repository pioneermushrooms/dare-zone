-- Last team standing
-- When a team has lost all its pilots (the arena's lives rule), it is out. The last team left wins the round.
-- This needs the arena to use lives, so that teams can be knocked out.
-- Change: GRACE = seconds at the start of a round when nobody can be counted out.
-- Change: WIN_TEXT = the words shown when a team wins.

local GRACE = 20
local WIN_TEXT = ' is the last team standing!'

local out = {}      -- teams that are knocked out, by team number
local grace = true

-- a new round: every team is back in, and the grace timer starts
on('round.started', function(e)
  out = {}
  grace = true
  timer('grace'):start(GRACE, 'Get ready')
end)

on('timer.ended:grace', function(e)
  grace = false
  announce('Go!')
end)

-- count the teams that still have pilots and are not out
local function teams_left()
  local seen, list = {}, {}
  for _, p in ipairs(players()) do
    if not out[p.team] and not seen[p.team] then
      seen[p.team] = true
      list[#list + 1] = p.team
    end
  end
  return list
end

on('team.out', function(e)
  if grace then return end
  out[e.team] = true
  local left = teams_left()
  if #left == 1 then
    win(left[1], 'Team ' .. left[1] .. WIN_TEXT)
  elseif #left == 0 then
    win(nil, 'Nobody is left!')
  end
end)
