Title: feat: reject future publication years (CAT-12, rule R3)
Declared type: feat
Labels: feat
Story: #12

Description:
Implements Example Map rule R3 for CAT-12. "Today" is UTC per the map's resolved question Q3.
The R3 acceptance scenarios (2026 accepted, 2027 rejected) now pass.

Declarations
- Protected paths touched: src/Catalogue.Api/Program.cs — registers PublicationYearRule in DI (one line).
- Contains AI-generated content committed under the developer's identity: no
