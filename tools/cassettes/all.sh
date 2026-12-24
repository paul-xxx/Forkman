# Перерисовать все кассеты: четыре процесса, около минуты
cd "$(dirname "$0")"; export PYTHONDONTWRITEBYTECODE=1
(python ecp.py ecp_extra ecp_uf; python basf.py) & (python ecp.py ecp_green ecp_ultra; python pioneer.py) &
(python samsung.py; python window.py) & (python reels.py basf_n4 basf_futura kenwood_nd kenwood_n; python reels.py basf_master kenwood_c50 kenwood_cd) & wait
