-- The number the book gives a chapter, where its title carries one. `ordinal` is the chapter's address and can differ:
-- an unnumbered chapter between 5 and 6 takes ordinal 6 and the book's chapter 6 ordinal 7; an appendix has no number.
-- Filled when a book is indexed; NULL until then, and citations name the chapter by its title.
ALTER TABLE chapter ADD COLUMN number INT;
