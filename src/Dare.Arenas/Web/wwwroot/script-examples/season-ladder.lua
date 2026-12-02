-- Weekly season ladder
-- Counts wins for each pilot, shows the top ten on screen, and starts a new season every week.
-- Pilots must be logged in to have their wins saved. The ladder text refreshes once a minute.
-- Change: LADDER_SIZE = how many pilots the ladder shows (1 to 50).
-- Change: SEASON_DAYS = how long a season lasts, in days.

local LADDER_SIZE = 10
local SEASON_DAYS = 7

-- the first time the script runs, a season starts now
arena.data.season = arena.data.season or 1
arena.data.season_ends = arena.data.season_ends or (now() + SEASON_DAYS * 86400)

-- a win for the pilots on the winning team who are here when the round ends
on('round.won', function(e)
  for _, p in ipairs(players()) do
    if p.team == e.team then
      p.data.wins = (p.data.wins or 0) + 1
    end
  end
end)

-- draw the ladder on the screen
local function show_ladder()
  local lines = {'Season ' .. arena.data.season .. ' wins'}
  for i, row in ipairs(top('wins', LADDER_SIZE)) do
    lines[#lines + 1] = i .. '. ' .. row.name .. ' ' .. row.value
  end
  text('ladder', table.concat(lines, ' | '))
end

-- once a minute: end the season if its time is up, then redraw
every(60, function()
  if now() > arena.data.season_ends then
    for_each_pilot_data(function(data, name)
      data.wins = 0       -- everyone starts again from zero
    end)
    arena.data.season = arena.data.season + 1
    arena.data.season_ends = now() + SEASON_DAYS * 86400
    announce('A new season begins: season ' .. arena.data.season)
  end
  show_ladder()
end)
