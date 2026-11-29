Implements Example Map rule R3 ("the publication year cannot be in the future"). "Today" is UTC, per the map's resolved question Q3. The R3 acceptance scenarios are already in `specs/catalogue/add_book.feature`.

Story: #__STORY_ADD__

Declarations
- Protected paths touched: `src/Catalogue.Api/Program.cs` — registers `PublicationYearRule` in DI (one line).
- Contains AI-generated content committed under the developer's identity: no
