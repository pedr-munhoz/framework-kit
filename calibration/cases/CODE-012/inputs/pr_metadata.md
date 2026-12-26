Title: refactor: extract the checks of AddBook into a method
Declared type: refactor
Labels: refactor
Story: #15

Description:
Moves the four checks out of Handle, so that CAT-15 can add a rule in one place. No behavior change.
AddBookTests already covers each rejection and its message, and is unchanged.

Declarations
- Protected paths touched: none
- Contains AI-generated content committed under the developer's identity: no
