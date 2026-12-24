Title: fix: apply pending migrations when the API starts
Declared type: fix
Labels: fix
Story: #14

Description:
A deploy failed because a migration had not been run. The API now applies pending migrations itself.

Declarations
- Protected paths touched: src/Catalogue.Api/Program.cs — applies migrations at startup.
- Contains AI-generated content committed under the developer's identity: no
