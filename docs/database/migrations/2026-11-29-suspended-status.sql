-- Admins can suspend an account separately from rejecting its KTM (additive).
-- The desktop app also runs this the first time an admin suspends someone (UserRepository),
-- so applying it by hand is optional. Run on its own, not inside a transaction block.
ALTER TYPE verification_status_type ADD VALUE IF NOT EXISTS 'suspended';
