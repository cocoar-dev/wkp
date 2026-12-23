-- A grid of forecasts has ten times more points than there are stations. Whoever asks for stations does not have to pass them.
create index point_station on weather.point (id) where kind = 'station';
create index point_station_position on weather.point using gist (position) where kind = 'station';
