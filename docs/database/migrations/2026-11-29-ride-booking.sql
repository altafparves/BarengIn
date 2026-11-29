-- ================================================================
-- BarengIn migration 2026-11-29: on-demand bookings + driver locations
-- Additive only (two new tables, no changes to existing ones), so older
-- app builds keep working. Safe to run more than once.
--   psql "$DATABASE_URL_UNPOOLED" -f docs/database/migrations/2026-11-29-ride-booking.sql
-- The desktop app also runs these statements on first use of the
-- booking or map screens, so a database it can reach migrates itself.
-- ================================================================

-- A rider's "book a ride" request; nearby drivers see it and one accepts.
-- Accepting creates a normal ride + accepted ride_request (matched_ride_id).
CREATE TABLE IF NOT EXISTS ride_booking (
    booking_id             SERIAL PRIMARY KEY,
    passenger_id           INT NOT NULL REFERENCES users(user_id) ON DELETE CASCADE,
    pickup_address         VARCHAR(255) NOT NULL,
    pickup_lat             DECIMAL(10,7) NOT NULL CHECK (pickup_lat BETWEEN -90 AND 90),
    pickup_lng             DECIMAL(10,7) NOT NULL CHECK (pickup_lng BETWEEN -180 AND 180),
    destination_faculty_id INT NOT NULL REFERENCES faculty(faculty_id),
    desired_departure      TIMESTAMP NOT NULL,
    seats                  SMALLINT NOT NULL DEFAULT 1 CHECK (seats BETWEEN 1 AND 6),
    offered_fare           DECIMAL(10,2) NOT NULL DEFAULT 0 CHECK (offered_fare >= 0),
    status                 VARCHAR(12) NOT NULL DEFAULT 'searching'
                           CHECK (status IN ('searching', 'matched', 'cancelled')),
    matched_driver_id      INT REFERENCES users(user_id) ON DELETE SET NULL,
    matched_ride_id        INT REFERENCES ride(ride_id) ON DELETE SET NULL,
    created_at             TIMESTAMP NOT NULL DEFAULT now(),
    responded_at           TIMESTAMP
);
CREATE INDEX IF NOT EXISTS idx_ride_booking_status ON ride_booking(status, desired_departure);
CREATE INDEX IF NOT EXISTS idx_ride_booking_passenger ON ride_booking(passenger_id);


-- Where a driver is now (shared from the Ride bookings tab), shown on riders' maps.
CREATE TABLE IF NOT EXISTS driver_location (
    driver_id  INT PRIMARY KEY REFERENCES users(user_id) ON DELETE CASCADE,
    area       VARCHAR(255) NOT NULL,
    lat        DECIMAL(10,7) NOT NULL CHECK (lat BETWEEN -90 AND 90),
    lng        DECIMAL(10,7) NOT NULL CHECK (lng BETWEEN -180 AND 180),
    is_online  BOOLEAN NOT NULL DEFAULT TRUE,
    updated_at TIMESTAMP NOT NULL DEFAULT now()
);
