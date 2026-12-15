# Mean of 9 slightly different lifts: one lift alone says little, the fingers slip at other moments.
# sh tests/liftset.sh "<settings>" [lift m]
H=../softbody-video/hand; i=0
for d in .030 .035 .040 .045 .050; do for l in 0 .002; do i=$((i+1))
 L=$(awk "BEGIN{print ${2:-.12}+$l}"); DOWN=$d ./tests/HandLiftHarness.exe assets/isotropic10-native-bank.bin $H $H/Lset$i.f32 $L "$1" > "$TEMP/lset$i.txt" & done; wait; done
cat "$TEMP"/lset?.txt "$TEMP"/lset10.txt | awk -v n="$1" '{for(k=0;k<6;k++){s[k]+=$(6+k)} if($6<lo||NR==1)lo=$6; if($6>hi)hi=$6; m+=$16; for(k=1;k<=NF;k++){if($k=="volume")v+=$(k+1); if($k=="tets")q+=$(k+1); if($k=="out")z+=$(k+1)} c++} END{printf "%-46s rise",n; for(k=0;k<6;k++)printf " %3.0f",s[k]/c; printf "  (lowest part %d..%d) moving %.2f, volume %.1f%%, squashed %.0f, inside out %.0f",lo,hi,m/c,v/c,q/c,z/c; print ""}'
