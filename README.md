
# KerbIntelligence

**Your space agency. Your people. Your story.**

KerbIntelligence is an AI-powered personnel and agency interaction mod for **Kerbal Space Program**, developed by **LEGION IX**.

Instead of treating the Kerbal Space Center as a collection of menus, KerbIntelligence lets you interact with the people running your space program. Talk to mission control, consult department heads, communicate with astronauts, and hold agency meetings.

Characters have their own identities, personalities, knowledge, and memories. They respond to the actual state of your career, remember previous conversations, and react to events as your space program develops.

**Version:** 0.5.0  
**Compatibility:** KSP 1.12.5  
**Developer:** LEGION IX

## Features

### A Living Space Agency

Talk directly with KSC personnel, including Gene Kerman, Wernher von Kerman, Mortimer Kerman, Linus Kerman, and other familiar faces.

Each character has a distinct role, personality, and perspective. Mission control understands your flights, scientists follow your research, and administrators know what's happening with your agency.

Your astronauts are part of the system too. Their personalities are influenced by their in-game traits, experience, and career history.

### Conversations That Remember

KerbIntelligence maintains persistent character memories and conversation histories.

Characters can remember earlier discussions, important events, and their experiences within your space program. Their memories remain associated with your career save, including across game sessions.

### Career-Aware Dialogue

Conversations are grounded in information from your actual KSP save, including:

- Active missions, spacecraft, crews, and orbital conditions
- Launches, landings, dockings, recoveries, and mission losses
- Contracts, funding, science, and reputation
- Research progress and facility upgrades
- Astronaut assignments, experience, and career histories
- Communication availability and mission circumstances

Characters receive information appropriate to their roles. An astronaut aboard a disconnected spacecraft won't magically know what's happening back at KSC.

### Meetings and Agency Communications

Bring personnel together for group conversations and departmental meetings.

Discuss your space program with multiple characters, organize conversations around agency responsibilities, and use configurable proactive communications to receive requests and updates from personnel.

### RP-1 Support

KerbIntelligence automatically detects **Realistic Progression One (RP-1)** and adapts to its career systems.

Integration includes historical agency personnel, leadership changes, appointments, and RP-1-specific career information.

### Choose Your AI Provider

KerbIntelligence supports:

- OpenRouter
- OpenAI
- Anthropic
- Google Gemini
- LM Studio
- Ollama
- Custom OpenAI-compatible endpoints

Configure your preferred provider and model through the in-game settings. Local and remotely hosted models are supported, depending on your setup.

**An AI provider must be configured to use character conversations.** Hosted providers may charge for API usage.

## Installation

### CKAN

Once available in the CKAN mod index:

1. Open CKAN and search for **KerbIntelligence**.
2. Select the mod.
3. Apply the changes.

### Manual Installation

1. Download the latest package from [GitHub Releases](https://github.com/Legion-IX/KerbIntelligence/releases).
2. Extract the ZIP archive.
3. Copy the included `GameData/Kerbintelligence` folder into your KSP installation's `GameData` directory.
4. Launch KSP.

**Required dependencies:** None.  
**Optional integration:** ClickThroughBlocker, Space Center Identity (characters use your agency's name).

## Getting Started

1. Load a career save and enter the Space Center.
2. Click the **KI icon** on the KSP toolbar.
3. Open **Provider Settings**.
4. Select a provider, enter your API key if required, and choose a model.
5. Test the connection.
6. Open **KSC Personnel** or **Astronauts** and start a conversation.

Your conversations and character memories are stored in your KSP save. Provider settings and credentials are stored separately in the mod's `PluginData` directory.

## Development

KerbIntelligence is in active development. Version 0.5.0 focuses on persistent characters, contextual conversations, agency interactions, and career integration.

For release history and changes, see [CHANGELOG.md](CHANGELOG.md).

## LEGION IX

Developed and maintained by **LEGION IX**.

---

*KerbIntelligence is an independent community modification and is not affiliated with or endorsed by Squad or Private Division.*
