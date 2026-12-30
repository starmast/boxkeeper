<!-- Is it about a security problem? Then please don't open a pull request. Use "Report a vulnerability" under the Security tab. -->

## What does it change, and why?

<!-- If there is an issue about it, write "Fixes #" and its number. For something big, please open an issue first, so that nobody works for nothing. -->

## How did you try it?

<!-- Which tests did you run? Did you see it in the panel or in the game? Say so if you couldn't try something. Pictures help when something looks different. -->

## Before you send it

Leave open what you didn't do, and cross out what doesn't apply (`~~like this~~`). CONTRIBUTING.md explains all of it.

- [ ] The panel's tests pass, and there is a test for what I changed.
- [ ] After a change in `addon/`: the self test passes on a real server.
- [ ] After a new or changed text: `node tools/languages.mjs check` finds nothing.
- [ ] After a change in how something works: the guides in `docs/` say so too.
- [ ] What the API guide promises still works.
- [ ] I may share this code under the MIT licence, and none of it comes from an addon that doesn't allow that.
- [ ] There are no passwords, keys, or names and Steam IDs of real players in it.
