# PipPhone design

**World:** Pip's house, a side-on cutaway in chunky pixels. Every room is a feature and its props are the data: notes on the study board are open to-dos, letters in the pigeonholes are new messages, the rooftop tank is the battery, chimney smoke is processor load, Pip acts out what Claude is doing. Tapping a room flies the camera in and a split-flap departure board takes over.

- Landscape 854x480 units, except the air mouse, which is held upright (`Gfx::upright`), drawn as quads in one batch (`src/gfx.rs`). 60 fps; about half that after 6 idle seconds.
- **Type:** the phone's own Roboto Condensed Bold. Signs 23, room titles 42, flaps 34, clock 58. Nothing below 22.
- **Colour:** ink 1B1A21, cream F7ECD3. Amber FFB52E = active or tappable, green 7FD48A = done or fine, red FF6B5E = needs you or late. Each room has one wall colour (`ROOMS` in `src/house.rs`), carried into its board. Walls darken after 19:00.
- **Motion:** one big move, the fly-in with the flaps settling left to right. Everything else is a prop doing its job. If Android's animations are off, everything snaps.
- **Touch:** targets are at least 55 units tall. Home is top left, and Back does the same.
- **Offline:** rooms that need the laptop say so; Study, Den and the last briefing keep working with no extra badge. The clock line says "laptop offline" or "away from home".
- **Writing:** Android's keyboard covers all but the first board row, so new words land there, with Cancel and Save in the header.
- **Pip talks in one bubble**, one thing at a time: a short notice, the briefing, a hint.
- **Talking** fills the screen: Listening, Sending, then what happened. Two big buttons, Throw away and Send. It never closes on its own before saying how it ended.
- After sending: Pip is thinking, then Pip says. The answer stays a minute, or until a tap.
- **Whole-screen moments:** a call (green 2F5D50, Decline left, Answer right) and find-my-phone. Slides turn the trackpad into two big halves.
- **Signal box:** Claude Code as a railway on the lawn. Chats are lines, a working Claude is a train with Pip driving, a permission request is a red semaphore. Allow and refuse need a real pull of the lever (104 units, with a click at the catch), never a tap. The cord stops the train. A run ends as a ticket. Vibrations are signal-box bell codes: one long "attention", 2-1 finished, 6 failed.
- **Icon:** Pip from `pip.ico`, whole pixels only, on the study's teal wall and floor. The status bar uses his white outline.
- **Night:** black, a dim amber clock that wanders a little, five frames a second. The first touch only wakes it.
- **Words:** plain and short. Say what is wrong and what fixes it.
- **Screen off means off:** the link closes and every thread stops after 5 seconds unless a focus timer, the laptop's sound or a lent microphone is in use. Listening in the background held the phone awake and emptied the battery in a day.
