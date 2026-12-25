
# Changelog

## 0.5.0

### Added

- **Space Center Identity support.** When Space Center Identity is installed and you have named your agency, characters know its name and full name, use it in conversations and meetings, and pick up a rename straight away. The main window shows it too. Space Center Identity stays optional.

## 0.4.1

### Fixed

- **RP-1 detection.** RP-1 games started with the stock KSC personnel instead of the RP-1 leadership. Minor typo. All fixed now!
- **Plugin version.** KSP now reports the correct plugin version instead of 0.1.0

## 0.4.0 — RP-1 Support

### Added

- **Automatic RP-1 detection.** KerbIntelligence automatically switches to RP-1 mode when Realistic Progression One is installed. No manual configuration is required.
- **RP-1 agency leadership.** Stock KSC personnel are replaced by the historical figures appointed through the Administration building.
  - Supports Administration, Chief Designer, Flight Director, and Chief Scientist.
  - Characters use their RP-1 names, biographies, and appointment information.
  - Unoccupied leadership positions remain vacant until an appointment is made.
  - Main and secondary contractors appear in agency briefings rather than as individual characters.
- **Leadership succession.** Appointments and departures are recorded in the agency log.
  - New leaders receive information about their predecessors and previous appointments.
  - Characters retain their memories when moving between positions.
  - Departing leaders are removed from active meetings, while their conversation histories remain preserved.
- **Expanded RP-1 career information.**
  - Agency Confidence
  - Engineers, researchers, and applicants
  - Active and completed programs, including objectives, deadlines, and funding
  - Launch complexes, mass limits, human-rating status, staffing, and construction queues
  - Astronaut retirement dates
- **RP-1 proactive communications.** Incoming communications are assigned to the appropriate appointed leaders. Vacant positions do not generate calls. Program-deadline warnings replace stock career funding and research reminders.
- **RP-1 conversation context.** Characters and conversations adapt to the historical, Earth-based setting of RP-1.
- **Role-aware meetings.** Speaker selection accounts for RP-1 leadership positions and responsibilities.

### Improved

- Leadership information is retained when Administration data is temporarily unavailable.
- RP-1 integration uses runtime detection without introducing a required dependency.

---

## 0.3.0 — Moderated Meetings

### Added

- **Moderated meeting mode.** A new conversation mode where participants speak individually according to the ongoing discussion. Moderated mode is the default for new meetings.
- **Speaker nominations.** KerbIntelligence suggests the next participant based on:
  - Direct mentions and questions
  - Unanswered questions
  - Professional responsibilities and relevant briefing information
  - Responses to disagreements
  - Follow-ups to previous statements
  - Character personality and astronaut attributes
  - Recent speaking activity
- **Meeting controls.**
  - **Let them speak** — Accept the suggested participant.
  - **Skip** — Pass over the suggested participant.
  - **Someone else** — Choose another participant.
  - **I'll speak** — Take the floor yourself.
  - **Interrupt** — Stop an ongoing response.
  - **Invite discussion** — Reopen the discussion.
  - **End meeting** — Conclude the meeting.
- **Optional model-assisted speaker selection.** An additional model request can be used to nominate participants. Disabled by default.
- **Configurable reply limits.** Set the maximum number of character responses per Director message, from 2 to 12. The default is 6.

### Improved

- Participants cannot speak twice consecutively.
- Repeated nominations are reduced to prevent individual characters from dominating discussions.
- Conversations naturally return control to the Director as discussions progress.
- Direct mentions take priority when selecting speakers.
- Skipped participants are not nominated again until the Director speaks.
- The Director can interrupt an ongoing response by sending a new message.
- Pending speaker nominations and meeting progress are preserved when saving and loading.
- Existing meetings retain their selected conversation mode.
- Settings from earlier versions are migrated to the updated meeting defaults.

---

## 0.2.0 — Agency Meetings & Communications

### Added

#### Agency Meetings

- **Group conversations.** Create meetings with any combination of KSC personnel and astronauts.
- **Economical mode.** Multiple participants respond through a single structured request.
- **Independent mode.** Each participant responds individually with access to the preceding discussion.
- Address participants directly using `@Name`.
- Add or remove meeting participants.
- Configure participant limits and conversation rounds.
- Continue discussions between characters manually.
- Record meeting decisions in the agency log and participant memories.
- Meeting summaries are available in individual character conversations.

#### Proactive Communications

- **Incoming communications.** Characters can request conversations in response to events in your space program.
- Supported triggers include:
  - Low life-support resources
  - Communication loss
  - Radiation exposure, solar storms, and equipment malfunctions
  - Crew health warnings
  - Landings, crew losses, and mission milestones
  - Completed contracts and research
  - Approaching asteroids and comets
  - Extended missions without contact
  - Idle astronauts
  - Low agency funds and available research opportunities
- Incoming communications can be accepted, postponed, dismissed, or muted.
- Per-character and global cooldowns prevent repeated notifications.
- Communications are restricted during time warp.
- Critical notifications appear as screen messages and inbox alerts.
- Incoming communications are preserved in career saves.
- Proactive communications are disabled by default and can be enabled in Settings.

#### Mod Integrations

- **Kerbalism**
  - Environmental and habitat radiation
  - Radiation shielding and magnetospheres
  - Solar storms
  - Habitat pressure, CO₂, living space, and comfort
  - Equipment malfunctions
  - Crew health, stress, and resource thresholds
- **SCANsat**
  - Planetary scanning and mapping coverage
- **kOS and MechJeb**
  - Vessel equipment information
  - kOS boot-file information
- **Principia**
  - Principia-aware orbital descriptions
  - Patched-conic encounter predictions disabled when Principia is active
- **Kopernicus and planet packs**
  - Support for modified celestial bodies
  - Planetary radius, gravity, atmosphere, rotation, and sphere of influence
  - Calculated escape velocities, orbital velocities, and synchronous orbit altitudes
- **Community Tech Tree, UnKerballed Start, and Custom Asteroids**
  - Automatic detection and career-context integration

All integrations are optional and detected automatically.

#### Expanded Career Awareness

- Science collected and available science by celestial body
- Predicted sphere-of-influence transitions
- Asteroid and comet tracking information
- Planetary and orbital reference data
- Support for standard and Earth-based game calendars
- Home-body identification
- Improved unit and reference-frame descriptions

#### Character Memories

Additional events are recorded in character and agency histories:

- Crew transfers
- Extravehicular activities
- Undocking and new mission records
- Science transmissions and recoveries
- Newly tracked asteroids and comets

#### Interface

- Resizable windows with adjustable UI scaling from 80% to 160%
- Improved window sizing and layout
- Individual chat message bubbles
- Message timestamps and speaker identification
- Copy buttons for individual messages
- Basic Markdown formatting
- Improved message composer
- Enter to send and Shift+Enter for new lines
- Animated typing indicators
- Retry controls for failed requests
- Meetings accessible from the dashboard
- Incoming communications badge
- Additional configuration options

#### Provider & Conversation Settings

- Configurable response lengths: Brief, Normal, and Detailed
- Adjustable conversation history limits
- Configurable briefing size
- Conversation summarization for older messages
- Improved prompt caching
- Anthropic and compatible OpenRouter cache support
- Cached token usage displayed in Diagnostics

### Fixed

- **Technology progression.** Corrected technology-tree detection for stock KSP, Community Tech Tree, and other custom configurations.
- **Incomplete responses.** Responses interrupted by token limits are now identified and can be completed using a Continue button.
- **Model compatibility.** Unsupported `:batch` model variants are excluded from model selection.
- **Asteroid and comet tracking.** Discovered objects with known orbits are now available in career briefings, including size class, signal lifetime, orbital information, and predicted encounters.
- **Docking information.** Docking ports connected in the editor are no longer incorrectly reported as active docking connections.
- **Docking partners.** Docked vessels now identify their connected partners and available docking ports.
- **Mission history.** Docking correctly closes the previous vessel mission record when vessels merge.
- **Missing game data.** Unavailable values are displayed as unknown rather than incorrectly reported as zero.
- **Request failures.** Failed requests retain the original message and provide a retry option.
- **Conversation formatting.** Model-generated text is prevented from injecting Unity rich-text formatting.

### Compatibility

- Existing saves from 0.1.0 are migrated automatically to the updated memory format.
- Kerbalism crew-health information depends on the active Kerbalism profile.
- Encounter predictions may differ slightly from Tracking Station calculations near sphere-of-influence boundaries.
- kOS and MechJeb integrations are informational only and do not control spacecraft.
- Markdown rendering supports a subset of formatting; tables are displayed as plain text.
- Economical meeting mode supports structured responses with fallback handling for alternative response formats.
