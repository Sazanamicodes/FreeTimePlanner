-- Run this in Supabase > SQL Editor. Uses the existing Supabase Auth users.
create table if not exists public.planner_records (
  user_id uuid not null default auth.uid() references auth.users(id) on delete cascade,
  kind text not null check (kind in ('activity','schedule','goal','availability','decision','goal_link')),
  id text not null,
  payload jsonb not null check (jsonb_typeof(payload) = 'object'),
  updated_at timestamptz not null default now(),
  primary key (user_id, kind, id)
);
alter table public.planner_records enable row level security;
revoke all on public.planner_records from anon;
grant usage on schema public to authenticated;
grant select, insert, update, delete on public.planner_records to authenticated;
drop policy if exists planner_owner on public.planner_records;
create policy planner_owner on public.planner_records for all to authenticated
  using ((select auth.uid()) = user_id)
  with check ((select auth.uid()) = user_id);
-- Each authenticated user can only read/change their own records, including on upsert.
