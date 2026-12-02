-- Credits and kill rewards
-- Every kill earns the killer credits, which are saved for next time (for pilots who are logged in).
-- Pilots see their total after each kill. Self-kills and team kills earn nothing. Nothing here spends credits yet.
-- Change: PER_KILL = the credits for one kill.
-- Change: BOUNTY_BONUS = true adds the dead pilot's bounty on top.

local PER_KILL = 1
local BOUNTY_BONUS = true

on('pilot.killed', function(e)
  local killer = e.killer
  local killed = e.killed
  if not killer or not killed then return end

  -- no credits for killing yourself or a pilot on your own team
  if killer.id == killed.id or killer.team == killed.team then return end

  -- the credits for this kill
  local gain = PER_KILL
  if BOUNTY_BONUS and e.bounty then
    gain = gain + e.bounty
  end

  -- killer.data is saved between rounds (only for pilots who are logged in)
  killer.data.credits = (killer.data.credits or 0) + gain

  -- a private message to the killer
  message(killer, 'Kill! +' .. gain .. ' credits (you have ' .. killer.data.credits .. ')')
end)

-- a welcome that shows the credits a returning pilot already has
on('pilot.entered', function(e)
  local credits = e.pilot.data.credits or 0
  message(e.pilot, 'Welcome back. Your credits: ' .. credits)
end)
