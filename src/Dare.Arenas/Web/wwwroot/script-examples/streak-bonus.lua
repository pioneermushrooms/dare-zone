-- Streak bonus
-- Pilots who kill several times without dying earn a bonus, and everyone is told.
-- The streak is only remembered while the script runs (it resets when the script reloads).
-- Change: STREAK_AT = the number of kills in a row that earns a bonus (3 means 3, 6, 9 ...).
-- Change: BONUS = the flag points paid for each streak.

local STREAK_AT = 3
local BONUS = 100

local streak = {}   -- kills in a row, by pilot id

on('pilot.killed', function(e)
  local killer = e.killer
  local killed = e.killed

  -- the pilot who died starts again from zero
  if killed then streak[killed.id] = 0 end

  -- the killer's streak grows by one
  if killer and killer.id ~= (killed and killed.id) then
    local n = (streak[killer.id] or 0) + 1
    streak[killer.id] = n

    -- every STREAK_AT kills in a row pays a bonus
    if n % STREAK_AT == 0 then
      pay(killer, BONUS)
      announce(killer.name .. ' has ' .. n .. ' kills in a row! +' .. BONUS)
    end
  end
end)

-- the streaks start fresh with every round
on('round.started', function(e)
  streak = {}
end)
