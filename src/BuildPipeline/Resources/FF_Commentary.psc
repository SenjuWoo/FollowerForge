Scriptname FF_Commentary extends ReferenceAlias
{Follower Forge - optional event commentary and affinity.

 Attached twice to one start-game-enabled quest: to an alias forced to the follower (Role 0)
 and to an alias forced to the player (Role 1). The player instance only listens for what
 happens to the player and forwards it; the follower instance owns all state and does all
 the talking, so there is one cooldown and one set of counters.

 Design notes, because the failure modes here are silent and land in people's saves:
  - Vanilla Papyrus only. No SKSE function is called, so it works on any install.
  - Never RegisterForUpdate: every timer is a single update that re-registers itself, so a
    script removed from the load order leaves no repeating timer behind.
  - Fail harmless. Every property may be None; a missing topic means that event stays silent,
    a missing faction means no affinity. Nothing here removes or replaces records.
  - The engine picks the line: Say() is given a topic, and the INFO conditions decide which
    line (if any) fits where she is, the time, the weather and her affinity.
  - Affinity is her rank in a private faction. It only goes up, and never past AffinityMax.}

; ---- filled in by Follower Forge; do not rename, saves bind to these ----

Int Property Role = 0 Auto
{0 on the follower's alias, 1 on the player's alias.}

Actor Property Follower Auto
Faction Property FollowerFaction Auto
{CurrentFollowerFaction: rank 0 or more while she follows.}
Faction Property AffinityFaction Auto
FormList Property VisitedLocations Auto
{Locations she has entered with you. Starts empty; grows in the save.}

Topic Property TopicLocationEntered Auto
Topic Property TopicLocationDiscoveredFirstTime Auto
Topic Property TopicFastTravelArrived Auto
Topic Property TopicPlayerSleepEnded Auto
Topic Property TopicPlayerLevelUp Auto
Topic Property TopicCombatWon Auto
Topic Property TopicPlayerLowHealth Auto
Topic Property TopicAmbient Auto
Topic Property TopicDawnBroke Auto
Topic Property TopicNightFell Auto
Topic Property TopicAffinityRankUp Auto
Topic Property TopicRecruited Auto
Topic Property TopicDismissed Auto

Int Property AmbientMinutes = 120 Auto
{Game minutes between ambient checks.}
Int Property CooldownSeconds = 90 Auto
{Real seconds between any two remarks.}
Int Property LowHealthPercent = 30 Auto
Int Property MaxDistance = 2048 Auto

Bool Property AffinityEnabled = false Auto
Int Property AffinityMax = 100 Auto
Int Property GainCombatWon = 1 Auto
Int Property GainDay = 2 Auto
Int Property GainLevelUp = 3 Auto
Int Property GainDiscovery = 1 Auto
Int[] Property Thresholds Auto
{Affinity ranks that fire TopicAffinityRankUp when crossed upward.}

; ---- runtime state (follower instance only) ----

Bool started = false
Bool wasFollowing = false
Int lastLevel = 0
Int lastDay = 0
Float lastHour = -1.0
Float lastSpoke = -100000.0
Bool inFight = false
Bool downedThisFight = false
Float fightStart = 0.0
Bool lowHealthSaid = false
Bool pendingCombatWon = false
Bool pendingRankUp = false
Bool pendingTravel = false
Bool pendingSleep = false
Location pendingLocation = None
Float pendingSince = 0.0

; ---------------------------------------------------------------------------------------------
; Start-up and reload
; ---------------------------------------------------------------------------------------------

Event OnInit()
	Setup()
EndEvent

Event OnPlayerLoadGame()
	; Only the player's alias receives this.
	Setup()
	FF_Commentary partner = Partner()
	If partner
		partner.Setup()
	EndIf
EndEvent

Function Setup()
	If Role != 0
		RegisterForSleep()
		Return
	EndIf
	Actor player = Game.GetPlayer()
	If !started
		started = true
		wasFollowing = IsFollowing()
		If player
			lastLevel = player.GetLevel()
		EndIf
		lastDay = Math.Floor(Utility.GetCurrentGameTime())
		lastHour = HourNow()
	EndIf
	; The real-time clock restarts at every game launch, so a remembered time from an earlier
	; session would block every remark (and every pending event) until the clock caught up.
	lastSpoke = -100000.0
	pendingSince = -100000.0
	If inFight
		fightStart = Utility.GetCurrentRealTime()
	EndIf
	RegisterForSingleUpdateGameTime(AmbientHours())
	If Follower && Follower.Is3DLoaded()
		RegisterForSingleUpdate(5.0)
	EndIf
EndFunction

FF_Commentary Function Partner()
	Quest owner = GetOwningQuest()
	If owner == None
		Return None
	EndIf
	Return owner.GetAlias(0) as FF_Commentary
EndFunction

; ---------------------------------------------------------------------------------------------
; Player events (Role 1) - forwarded to the follower instance
; ---------------------------------------------------------------------------------------------

Event OnLocationChange(Location akOldLoc, Location akNewLoc)
	If Role != 1
		Return
	EndIf
	FF_Commentary partner = Partner()
	If partner
		partner.NotePlayerLocation(akNewLoc)
	EndIf
EndEvent

Event OnPlayerFastTravelEnd(Float afTravelGameTimeHours)
	If Role != 1
		Return
	EndIf
	FF_Commentary partner = Partner()
	If partner
		partner.NotePlayerTravelled()
	EndIf
EndEvent

Event OnSleepStop(Bool abInterrupted)
	If Role != 1
		Return
	EndIf
	FF_Commentary partner = Partner()
	If partner
		partner.NotePlayerSlept()
	EndIf
EndEvent

; Each of these waits a moment before speaking: the screen is still fading in, she may not be
; loaded yet, and a fast travel also reports a location change that it should replace.
Function NotePlayerLocation(Location newLoc)
	If newLoc == None
		Return
	EndIf
	pendingLocation = newLoc
	pendingSince = Utility.GetCurrentRealTime()
	RegisterForSingleUpdate(3.0)
EndFunction

Function NotePlayerTravelled()
	pendingTravel = true
	pendingSince = Utility.GetCurrentRealTime()
	RegisterForSingleUpdate(3.0)
EndFunction

Function NotePlayerSlept()
	pendingSleep = true
	pendingSince = Utility.GetCurrentRealTime()
	RegisterForSingleUpdate(3.0)
EndFunction

; ---------------------------------------------------------------------------------------------
; Follower events (Role 0)
; ---------------------------------------------------------------------------------------------

Event OnLoad()
	If Role == 0
		RegisterForSingleUpdate(2.0)
	EndIf
EndEvent

Event OnCombatStateChanged(Actor akTarget, Int aeCombatState)
	If Role != 0
		Return
	EndIf
	If aeCombatState != 0
		; 1 = fighting, 2 = searching. Both are still the same fight.
		If !inFight
			inFight = true
			downedThisFight = false
			lowHealthSaid = false
			fightStart = Utility.GetCurrentRealTime()
		EndIf
		RegisterForSingleUpdate(2.0)
	ElseIf inFight
		inFight = false
		; A real fight lasts a few seconds; a stray aggro flicker does not count as a win.
		If Utility.GetCurrentRealTime() - fightStart >= 4.0 && !downedThisFight
			pendingCombatWon = true
			pendingSince = Utility.GetCurrentRealTime()
			RegisterForSingleUpdate(3.0)
		EndIf
	EndIf
EndEvent

Event OnEnterBleedout()
	If Role == 0
		; She went down. Whatever happens next, she did not come through this one on her feet.
		downedThisFight = true
	EndIf
EndEvent

; ---------------------------------------------------------------------------------------------
; Real-time tick: pending events, recruit/dismiss, low health. Runs only while she is loaded
; or something is pending; each tick schedules at most one more.
; ---------------------------------------------------------------------------------------------

Event OnUpdate()
	If Role != 0 || Follower == None
		Return
	EndIf
	Float now = Utility.GetCurrentRealTime()

	CheckFollowing()

	If inFight
		CheckLowHealth()
	ElseIf pendingCombatWon && now - pendingSince >= 2.5
		pendingCombatWon = false
		If !Follower.IsInCombat() && !Follower.IsDead()
			Gain(GainCombatWon)
			SayEvent(TopicCombatWon, false, true, false)
		EndIf
	EndIf

	If pendingTravel && now - pendingSince >= 2.5
		pendingTravel = false
		If pendingLocation
			RememberLocation(pendingLocation)
			pendingLocation = None
		EndIf
		SayEvent(TopicFastTravelArrived, false, true, false)
	ElseIf pendingSleep && now - pendingSince >= 2.5
		pendingSleep = false
		SayEvent(TopicPlayerSleepEnded, false, true, false)
	ElseIf pendingLocation && now - pendingSince >= 2.5
		Location loc = pendingLocation
		pendingLocation = None
		HandleLocation(loc)
	EndIf

	If pendingRankUp
		If TopicAffinityRankUp == None || SayEvent(TopicAffinityRankUp, false, true, true)
			pendingRankUp = false
		EndIf
	EndIf

	If inFight
		RegisterForSingleUpdate(2.0)
	ElseIf pendingCombatWon || pendingTravel || pendingSleep || pendingLocation
		RegisterForSingleUpdate(1.0)
	ElseIf Follower.Is3DLoaded()
		RegisterForSingleUpdate(5.0)
	EndIf
EndEvent

Function CheckFollowing()
	Bool now = IsFollowing()
	If now == wasFollowing
		Return
	EndIf
	; Hiring and dismissing happen in conversation. Wait until it is over, then react.
	If Utility.IsInMenuMode() || Follower.IsInDialogueWithPlayer()
		Return
	EndIf
	wasFollowing = now
	If now
		SayEvent(TopicRecruited, false, false, true)
	Else
		SayEvent(TopicDismissed, false, false, true)
	EndIf
EndFunction

Function CheckLowHealth()
	If lowHealthSaid || TopicPlayerLowHealth == None
		Return
	EndIf
	Actor player = Game.GetPlayer()
	If player && (player.GetActorValuePercentage("Health") * 100.0) < (LowHealthPercent as Float)
		If SayEvent(TopicPlayerLowHealth, true, true, false)
			lowHealthSaid = true
		EndIf
	EndIf
EndFunction

; ---------------------------------------------------------------------------------------------
; Game-time tick: ambient remarks, days together, level-ups, dawn and dusk.
; ---------------------------------------------------------------------------------------------

Event OnUpdateGameTime()
	If Role != 0
		Return
	EndIf
	GameTick()
	RegisterForSingleUpdateGameTime(AmbientHours())
EndEvent

Function GameTick()
	If Follower == None
		Return
	EndIf
	Actor player = Game.GetPlayer()
	Bool following = IsFollowing()
	Float now = Utility.GetCurrentGameTime()

	Int today = Math.Floor(now)
	If today > lastDay
		lastDay = today
		If following
			Gain(GainDay)
		EndIf
	EndIf

	Float hour = HourNow()
	Bool dawn = false
	Bool dusk = false
	If lastHour >= 0.0
		dawn = Crossed(lastHour, hour, 6.0)
		dusk = Crossed(lastHour, hour, 20.0)
	EndIf
	lastHour = hour

	; One remark per tick at most, the rarest event first.
	If CheckLevel(following)
		Return
	EndIf
	If !following
		Return
	EndIf
	If pendingRankUp && TopicAffinityRankUp
		If SayEvent(TopicAffinityRankUp, false, true, true)
			pendingRankUp = false
			Return
		EndIf
	EndIf
	If dawn && SayEvent(TopicDawnBroke, false, true, false)
		Return
	EndIf
	If dusk && SayEvent(TopicNightFell, false, true, false)
		Return
	EndIf
	If player && !player.IsSneaking()
		SayEvent(TopicAmbient, false, true, false)
	EndIf
EndFunction

; Returns true when she remarked on it.
Bool Function CheckLevel(Bool following)
	Actor player = Game.GetPlayer()
	If player == None
		Return false
	EndIf
	Int level = player.GetLevel()
	If level <= lastLevel
		Return false
	EndIf
	lastLevel = level
	If !following
		Return false
	EndIf
	Gain(GainLevelUp)
	Return SayEvent(TopicPlayerLevelUp, false, true, false)
EndFunction

Function HandleLocation(Location loc)
	If !IsFollowing()
		Return
	EndIf
	Bool first = RememberLocation(loc)
	If first
		Gain(GainDiscovery)
	EndIf
	; A level-up noticed on the way in is the rarer event, so it wins the one remark.
	If CheckLevel(true)
		Return
	EndIf
	If first && SayEvent(TopicLocationDiscoveredFirstTime, false, true, false)
		Return
	EndIf
	SayEvent(TopicLocationEntered, false, true, false)
EndFunction

; Adds the location to her list. True the first time, false if she had been there with you.
Bool Function RememberLocation(Location loc)
	If loc == None || VisitedLocations == None || !IsFollowing()
		Return false
	EndIf
	If VisitedLocations.HasForm(loc)
		Return false
	EndIf
	VisitedLocations.AddForm(loc)
	Return true
EndFunction

; ---------------------------------------------------------------------------------------------
; Helpers
; ---------------------------------------------------------------------------------------------

Bool Function IsFollowing()
	If Follower == None || FollowerFaction == None
		Return false
	EndIf
	Return Follower.GetFactionRank(FollowerFaction) >= 0
EndFunction

; Says one line from the topic if every rule allows it. Returns true when she spoke.
;   combatOk:      the event belongs to a fight, so combat does not silence it
;   needFollowing: only while she follows (everything except recruit and dismiss)
;   ignoreCooldown: important enough to skip the global cooldown
Bool Function SayEvent(Topic akTopic, Bool combatOk, Bool needFollowing, Bool ignoreCooldown)
	If akTopic == None || Follower == None
		Return false
	EndIf
	If needFollowing && !IsFollowing()
		Return false
	EndIf
	If !Follower.Is3DLoaded() || Follower.IsDead() || Follower.IsBleedingOut()
		Return false
	EndIf
	If Utility.IsInMenuMode() || Follower.IsInDialogueWithPlayer()
		Return false
	EndIf
	Actor player = Game.GetPlayer()
	If player == None
		Return false
	EndIf
	If !combatOk && (Follower.IsInCombat() || player.IsInCombat())
		Return false
	EndIf
	If MaxDistance > 0 && Follower.GetDistance(player) > (MaxDistance as Float)
		Return false
	EndIf
	Float now = Utility.GetCurrentRealTime()
	If now < lastSpoke
		lastSpoke = -100000.0
	EndIf
	If !ignoreCooldown && (now - lastSpoke) < (CooldownSeconds as Float)
		Return false
	EndIf
	lastSpoke = now
	Follower.Say(akTopic)
	Return true
EndFunction

Function Gain(Int amount)
	If !AffinityEnabled || AffinityFaction == None || Follower == None || amount <= 0
		Return
	EndIf
	Int before = Follower.GetFactionRank(AffinityFaction)
	If before < 0
		before = 0
	EndIf
	Int after = before + amount
	If after > AffinityMax
		after = AffinityMax
	EndIf
	If after <= before
		Return
	EndIf
	Follower.SetFactionRank(AffinityFaction, after)
	If Thresholds
		Int i = 0
		While i < Thresholds.Length
			If before < Thresholds[i] && after >= Thresholds[i]
				pendingRankUp = true
			EndIf
			i += 1
		EndWhile
	EndIf
EndFunction

Float Function AmbientHours()
	Int minutes = AmbientMinutes
	If minutes < 10
		minutes = 10
	EndIf
	Return (minutes as Float) / 60.0
EndFunction

Float Function HourNow()
	Float now = Utility.GetCurrentGameTime()
	Return (now - (Math.Floor(now) as Float)) * 24.0
EndFunction

; True when the clock passed the boundary hour between two ticks, including across midnight.
Bool Function Crossed(Float fromHour, Float toHour, Float boundary)
	If toHour >= fromHour
		Return fromHour < boundary && boundary <= toHour
	EndIf
	Return fromHour < boundary || boundary <= toHour
EndFunction
