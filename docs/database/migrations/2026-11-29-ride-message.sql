-- Trip chat between a driver and the riders they accepted (additive).
-- The desktop app also runs this on first use (MessageRepository), so applying it by hand is optional.
CREATE TABLE IF NOT EXISTS ride_message (
    message_id SERIAL PRIMARY KEY,
    ride_id    INT NOT NULL REFERENCES ride(ride_id) ON DELETE CASCADE,
    sender_id  INT NOT NULL REFERENCES users(user_id) ON DELETE CASCADE,
    body       VARCHAR(500) NOT NULL CHECK (length(btrim(body)) > 0),
    sent_at    TIMESTAMP NOT NULL DEFAULT now()
);
CREATE INDEX IF NOT EXISTS idx_ride_message_ride ON ride_message(ride_id, message_id);

-- One account rides and drives: give every existing student both rows (no schema change).
INSERT INTO passenger (user_id, home_address, default_pickup_lat, default_pickup_lng)
SELECT user_id, '-', -7.75, 110.38 FROM users WHERE role <> 'admin'
ON CONFLICT (user_id) DO NOTHING;
INSERT INTO driver (user_id, license_number)
SELECT user_id, 'AB-' || user_id || '-UGM' FROM users WHERE role <> 'admin'
ON CONFLICT (user_id) DO NOTHING;
