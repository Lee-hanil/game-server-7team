-- ═══════════════════════════════════════════════════════════════
--  7team 2인 협동 미로 탈출 — MySQL 스키마 (MySQL 8.0 이상)
--
--  실행 : MySQL Workbench 에서 이 파일을 열고 전체 실행(번개 아이콘),
--         또는  mysql -u root -p < sql/schema.sql
--  다음 : sql/seed.sql (스테이지 맵, 아이템 종류)
--
--  ※ 서버를 켰는데 maze_escape_22220677 DB 가 없으면 서버가 이 파일과 seed.sql 을 자동으로 실행합니다.
--  ※ 다시 실행하면 테이블을 지우고 새로 만듭니다 (기록이 모두 지워짐).
--
--  게임 방식 : 두 사람이 캐릭터 하나를 같이 움직입니다 (방장 W·S, 들어온 사람 A·D).
--             캐릭터는 멈추지 않고 stages.step_ms 마다 한 칸씩 나아가며, 벽·장애물에 부딪히면 둘 다 재시작.
--
--  ERD 의 item_pickups(코인 획득 기록)는 MongoDB match_logs 컬렉션의 pickups 배열로 옮겼습니다.
--  이동 궤적·사망 위치처럼 판마다 모양이 다른 로그는 MongoDB 에,
--  판 결과·점수처럼 정확히 맞아야 하는 것은 MySQL 에 트랜잭션으로 저장합니다.
-- ═══════════════════════════════════════════════════════════════

CREATE DATABASE IF NOT EXISTS maze_escape_22220677
    DEFAULT CHARACTER SET utf8mb4
    DEFAULT COLLATE utf8mb4_0900_ai_ci;

USE maze_escape_22220677;

DROP VIEW  IF EXISTS v_rankings;
DROP TABLE IF EXISTS match_results;
DROP TABLE IF EXISTS matches;
DROP TABLE IF EXISTS players;
DROP TABLE IF EXISTS item_types;
DROP TABLE IF EXISTS stages;

-- ───────────────────────────────────────────────
-- 스테이지 맵 (서버가 켜질 때 메모리로 올려서 판정에 씀)
-- ───────────────────────────────────────────────
CREATE TABLE stages (
    id            INT          NOT NULL,
    name          VARCHAR(30)  NOT NULL,
    width         INT          NOT NULL,
    height        INT          NOT NULL,
    step_ms       INT          NOT NULL DEFAULT 200 COMMENT '캐릭터가 한 칸 나아가는 간격(ms). 작을수록 빠르고 어려움',
    map_data      JSON         NOT NULL COMMENT '맵 한 줄씩 문자열 배열. # 벽, X 장애물, C 코인, D 보석, G 종점, S 출발점, . 빈칸',
    spawn_points  JSON         NOT NULL COMMENT '출발점 [[x,y], ...] (첫 번째를 씀)',
    total_coins   INT          NOT NULL,
    PRIMARY KEY (id)
) ENGINE = InnoDB COMMENT '맵 하나';

-- ───────────────────────────────────────────────
-- 아이템 종류 (코인 하나의 점수)
-- ───────────────────────────────────────────────
CREATE TABLE item_types (
    id     INT          NOT NULL,
    code   VARCHAR(20)  NOT NULL,
    name   VARCHAR(20)  NOT NULL,
    score  INT          NOT NULL,
    tile   CHAR(1)      NOT NULL COMMENT '맵에서 이 아이템을 나타내는 문자',
    PRIMARY KEY (id),
    UNIQUE KEY uq_item_types_code (code),
    UNIQUE KEY uq_item_types_tile (tile)
) ENGINE = InnoDB COMMENT '아이템 종류';

-- ───────────────────────────────────────────────
-- 접속 한 번 = 한 행 (닉네임은 1회성)
--   id 는 서버가 메모리에서 바로 발급합니다 (서버 시작 때 MAX(id) 다음부터).
--   그래서 DB 저장을 기다리지 않고 NICKNAME_OK 를 보낼 수 있고, 저장은 저장 큐가 나중에 합니다.
-- ───────────────────────────────────────────────
CREATE TABLE players (
    id               INT          NOT NULL,
    nickname         VARCHAR(12)  NOT NULL,
    ip               VARCHAR(45)  NOT NULL,
    joined_at        DATETIME(3)  NOT NULL,
    left_at          DATETIME(3)  NULL     COMMENT 'NULL = 접속 중',
    -- 닉네임은 영구 UNIQUE 가 아니라 "접속 중인 사람끼리만" 겹치면 안 됩니다.
    -- MySQL 에는 부분 인덱스(WHERE left_at IS NULL)가 없어서 생성 열로 같은 효과를 냅니다.
    -- 나간 사람은 NULL 이 되고, UNIQUE 인덱스는 NULL 끼리는 겹쳐도 됩니다.
    active_nickname  VARCHAR(12)  GENERATED ALWAYS AS (IF(left_at IS NULL, nickname, NULL)) STORED,
    PRIMARY KEY (id),
    UNIQUE KEY uq_players_active_nickname (active_nickname),
    KEY ix_players_nickname (nickname)
) ENGINE = InnoDB COMMENT '접속 1회';

-- ───────────────────────────────────────────────
-- 한 판 (판이 끝날 때 저장: 클리어 또는 중간 이탈)
-- ───────────────────────────────────────────────
CREATE TABLE matches (
    id             BIGINT       NOT NULL,
    stage_id       INT          NOT NULL,
    room_code      CHAR(6)      NOT NULL,
    status         ENUM('CLEAR', 'ABANDON') NOT NULL,
    attempt_count  INT          NOT NULL,
    started_at     DATETIME(3)  NOT NULL,
    ended_at       DATETIME(3)  NOT NULL,
    clear_time_ms  INT          NULL     COMMENT '클리어한 판만. 재시작해도 리셋하지 않고 판 시작부터 잰 시간',
    team_score     INT          NOT NULL DEFAULT 0,
    PRIMARY KEY (id),
    KEY ix_matches_ranking (stage_id, status, team_score, clear_time_ms, attempt_count),
    CONSTRAINT fk_matches_stage FOREIGN KEY (stage_id) REFERENCES stages (id)
) ENGINE = InnoDB COMMENT '한 판';

-- ───────────────────────────────────────────────
-- 한 판의 플레이어 한 명 기록
-- ───────────────────────────────────────────────
CREATE TABLE match_results (
    match_id         BIGINT  NOT NULL,
    player_id        INT     NOT NULL,
    control_keys     CHAR(2) NOT NULL COMMENT '맡은 키 : WS (방장, 위·아래) / AD (들어온 사람, 왼쪽·오른쪽)',
    coins_collected  INT     NOT NULL COMMENT '클리어한(마지막) 시도에서 이 사람이 방향을 정하고 있을 때 먹은 코인 수',
    deaths_count     INT     NOT NULL COMMENT '이 사람 방향일 때 벽·장애물에 부딪힌 횟수 (판 전체)',
    turns_count      INT     NOT NULL DEFAULT 0 COMMENT '방향을 바꾼 횟수 (판 전체)',
    score            INT     NOT NULL,
    PRIMARY KEY (match_id, player_id),
    KEY ix_match_results_player (player_id),
    CONSTRAINT fk_results_match  FOREIGN KEY (match_id)  REFERENCES matches (id) ON DELETE CASCADE,
    CONSTRAINT fk_results_player FOREIGN KEY (player_id) REFERENCES players (id)
) ENGINE = InnoDB COMMENT '판별 개인 기록';

-- ───────────────────────────────────────────────
-- 랭킹 뷰 (저장 안 함). 클리어한 판만, 점수 높은 순 → 시간 짧은 순 → 시도 적은 순
--   실시간 순위는 Redis Sorted Set 으로 조회하고, 이 뷰는 Redis 를 다시 채우거나
--   Redis 가 꺼져 있을 때 대신 씁니다.
-- ───────────────────────────────────────────────
CREATE VIEW v_rankings AS
SELECT  m.stage_id,
        m.id AS match_id,
        GROUP_CONCAT(p.nickname ORDER BY p.id SEPARATOR ' & ') AS nicknames,
        m.team_score,
        m.clear_time_ms,
        m.attempt_count,
        m.ended_at
FROM    matches m
JOIN    match_results r ON r.match_id = m.id
JOIN    players p       ON p.id = r.player_id
WHERE   m.status = 'CLEAR'
GROUP BY m.id;
